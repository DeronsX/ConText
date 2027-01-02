import Cocoa
import Carbon

struct Cancelled: Error {}

func askField(_ field: Object) throws -> String {
    let alert = NSAlert()
    alert.messageText = field["Name"] as? String ?? "Значение"
    alert.informativeText = field["Hint"] as? String ?? ""
    let kind = field["Kind"] as? Int ?? 0
    let initial = field["Default"] as? String ?? ""
    let view = NSRect(x: 0, y: 0, width: 340, height: 28)
    let read: () -> String
    if kind == 2 {
        let choices = field["Choices"] as? [String] ?? []
        if field["Multiple"] as? Bool == true {
            let sep = field["Separator"] as? String ?? ", "
            let buttons = choices.map { NSButton(checkboxWithTitle: $0, target: nil, action: nil) }
            for b in buttons where initial.components(separatedBy: sep).contains(b.title) { b.state = .on }
            let stack = NSStackView(views: buttons)
            stack.orientation = .vertical; stack.alignment = .leading
            let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: 340, height: 154))
            stack.frame.size = stack.fittingSize
            scroll.hasVerticalScroller = true; scroll.documentView = stack
            alert.accessoryView = scroll
            read = { buttons.filter { $0.state == .on }.map(\.title).joined(separator: sep) }
        } else {
            let select = NSPopUpButton(frame: view)
            select.addItems(withTitles: choices)
            if choices.contains(initial) { select.selectItem(withTitle: initial) }
            alert.accessoryView = select
            read = { select.titleOfSelectedItem ?? "" }
        }
    } else if kind == 1 {
        let scroll = NSTextView.scrollableTextView()
        scroll.frame = NSRect(x: 0, y: 0, width: 340, height: 120)
        let text = scroll.documentView as! NSTextView
        text.isRichText = false; text.string = initial
        alert.accessoryView = scroll
        alert.window.initialFirstResponder = text
        read = { text.string }
    } else {
        let text = NSTextField(frame: view)
        text.stringValue = initial
        if initial.isEmpty && (kind == 4 || kind == 5) {
            let f = DateFormatter()
            let pattern = field["Format"] as? String ?? ""
            f.dateFormat = pattern.isEmpty ? (kind == 4 ? "dd.MM.yyyy" : "HH:mm") : pattern
            text.stringValue = f.string(from: Date())
        }
        alert.accessoryView = text
        alert.window.initialFirstResponder = text
        read = { text.stringValue }
    }
    alert.addButton(withTitle: "Вставить")
    alert.addButton(withTitle: "Отмена").keyEquivalent = "\u{1b}"
    while alert.runModal() == .alertFirstButtonReturn {
        let s = read()
        if field["Required"] as? Bool == true && s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            alert.informativeText = "Заполните обязательное поле."
        } else if kind == 3 && !s.isEmpty && Double(s.replacingOccurrences(of: ",", with: ".")) == nil {
            alert.informativeText = "Введите число."
        } else { return s }
    }
    throw Cancelled()
}

final class PasteboardLease {
    private typealias Block = [NSPasteboard.PasteboardType: Data]
    private let pb: NSPasteboard
    private var old: [Block]?
    private var stamp = -1
    private var timer: Timer?
    init(_ board: NSPasteboard = .general) { pb = board }
    func userText() -> String {
        if stamp == pb.changeCount, let copy = old {
            return copy.first?[.string].flatMap { String(data: $0, encoding: .utf8) } ?? ""
        }
        return pb.string(forType: .string) ?? ""
    }
    func publish(_ text: String) -> Bool {
        let start = pb.changeCount
        if start != stamp || old == nil {
            old = nil
            var copy = [Block](), left = 48 * 1024 * 1024
            guard let items = pb.pasteboardItems, items.count <= 256 else { return false }
            for item in items {
                var block = Block()
                for type in item.types {
                    guard let data = item.data(forType: type), data.count <= left else { return false }
                    left -= data.count
                    block[type] = data
                }
                guard !block.isEmpty else { return false }
                copy.append(block)
            }
            guard pb.changeCount == start else { return false }
            old = copy
        }
        let payload = NSPasteboardItem()
        guard payload.setString(text, forType: .string),
              payload.setData(Data(), forType: .init("org.nspasteboard.TransientType")),
              pb.changeCount == start else { return false }
        pb.prepareForNewContents(with: .currentHostOnly)
        let ok = pb.writeObjects([payload])
        stamp = pb.changeCount
        timer?.invalidate()
        if !ok { restore(); return false }
        timer = Timer.scheduledTimer(withTimeInterval: 0.38, repeats: false) { [weak self] _ in self?.restore() }
        return true
    }
    var ownsPayload: Bool { old != nil && stamp == pb.changeCount }
    func restore() {
        timer?.invalidate()
        defer { old = nil; stamp = -1 }
        guard let blocks = old, stamp == pb.changeCount else { return }
        let items = blocks.map { block -> NSPasteboardItem in
            let item = NSPasteboardItem()
            for (type, data) in block { item.setData(data, forType: type) }
            return item
        }
        guard stamp == pb.changeCount else { return }
        pb.clearContents()
        if !items.isEmpty { pb.writeObjects(items) }
    }
}

struct Destination {
    let pid: pid_t
    let element: AXUIElement
    static func current(_ pid: pid_t) -> Destination? {
        guard !IsSecureEventInputEnabled(), pid != getpid(),
              NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else { return nil }
        let app = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(app, 0.12)
        var ref: CFTypeRef?
        guard AXUIElementCopyAttributeValue(app, kAXFocusedUIElementAttribute as CFString, &ref) == .success,
              let found = ref, CFGetTypeID(found) == AXUIElementGetTypeID() else { return nil }
        let el = found as! AXUIElement
        AXUIElementSetMessagingTimeout(el, 0.12)
        var role: CFTypeRef?
        let status = AXUIElementCopyAttributeValue(el, kAXSubroleAttribute as CFString, &role)
        guard status == .success || status == .attributeUnsupported || status == .noValue,
              (role as? String) != "AXSecureTextField" else { return nil }
        return Destination(pid: pid, element: el)
    }
    var valid: Bool {
        guard let now = Self.current(pid) else { return false }
        return CFEqual(element, now.element)
    }
    func suffixMatches(_ expected: String) -> Bool {
        // Where supported, check only the shortcut range. Never read the full field.
        var ref: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXSelectedTextRangeAttribute as CFString, &ref) == .success,
              let item = ref, CFGetTypeID(item) == AXValueGetTypeID() else { return true }
        var range = CFRange()
        guard AXValueGetValue(item as! AXValue, .cfRange, &range), range.length == 0,
              range.location >= expected.utf16.count else { return false }
        range.location -= expected.utf16.count; range.length = expected.utf16.count
        guard let param = AXValueCreate(.cfRange, &range) else { return false }
        var value: CFTypeRef?
        guard AXUIElementCopyParameterizedAttributeValue(element, kAXStringForRangeParameterizedAttribute as CFString,
                                                         param, &value) == .success else { return true }
        return value as? String == expected
    }
}

let eventTag: Int64 = 0x434f4e54455854
func insertText(_ text: String, removing: String, left: Int, target: Destination, lease: PasteboardLease) {
    guard !text.isEmpty, !text.contains("\0"), left <= 8000, target.valid, target.suffixMatches(removing) else { return }
    let source = CGEventSource(stateID: .privateState)
    var events = [CGEvent]()
    func key(_ code: CGKeyCode, flags: CGEventFlags = [], packet: [UniChar] = []) -> Bool {
        for down in [true, false] {
            guard let e = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: down) else { return false }
            e.flags = flags
            e.setIntegerValueField(.eventSourceUserData, value: eventTag)
            if !packet.isEmpty {
                packet.withUnsafeBufferPointer { buf in
                    e.keyboardSetUnicodeString(stringLength: buf.count, unicodeString: buf.baseAddress!)
                }
            }
            events.append(e)
        }
        return true
    }
    for _ in removing { guard key(51) else { return } }
    let published = lease.publish(text)
    var submitted = false
    defer { if published && !submitted { lease.restore() } }
    if published {
        guard key(9, flags: .maskCommand) else { return }
    } else {
        guard text.utf16.count <= 8000, !text.contains(where: { $0.isNewline || $0 == "\t" }) else { return }
        for ch in text {
            let units = Array(String(ch).utf16)
            guard units.count <= 20, key(0, packet: units) else { return }
        }
    }
    for _ in 0..<left { guard key(123) else { return } }
    guard target.valid, !published || lease.ownsPayload else { return }
    submitted = true
    for event in events { event.postToPid(target.pid) }
}
