import Cocoa
import SwiftUI
import Carbon

final class Options: ObservableObject {
    @Published var index = 0
    @Published var rows = [Snippet]()
    var choose: ((Int) -> Void)?
}
struct ChoicesView: View {
    @ObservedObject var model: Options
    var body: some View {
        ScrollViewReader { reader in
            ScrollView {
                VStack(spacing: 2) {
                    ForEach(Array(model.rows.enumerated()), id: \.offset) { i, row in
                        Button { model.choose?(i) } label: {
                            HStack {
                                if row.folder { Image(systemName: "folder") }
                                Text(row.title).lineLimit(1)
                                Spacer()
                                Text(row.keys.first ?? "").lineLimit(1).opacity(0.8)
                            }.padding(.horizontal, 12).frame(height: 34)
                                .background(model.index == i ? accent : Color.clear, in: RoundedRectangle(cornerRadius: 7))
                                .foregroundStyle(model.index == i ? Color.white : .primary)
                                .contentShape(Rectangle())
                        }.buttonStyle(.plain).id(i)
                    }
                }
            }.onChange(of: model.index) { i in reader.scrollTo(i) }
        }.padding(8).background(.regularMaterial)
    }
}
final class Expansion {
    private unowned let store: Store
    private var matcher: Matcher
    private var tap: CFMachPort?
    private var source: CFRunLoopSource?
    private var pending: DispatchWorkItem?
    private var lastPID: pid_t = 0
    private let options = Options()
    private let lease = PasteboardLease()
    private var menu: NSPanel?
    private var held = Set<Int>()
    private var asking = false
    private var shortcut: Match?
    private var destination: Destination?
    init(_ store: Store) { self.store = store; matcher = Matcher(store.library) }
    func update() { reset(); matcher = Matcher(store.library) }
    func userText() -> String { lease.userText() }
    func requestAccess() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        if !AXIsProcessTrustedWithOptions([key: true] as CFDictionary) {
            if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
                NSWorkspace.shared.open(url)
            }
        }
    }
    func toggle() {
        if tap != nil { stop(); UserDefaults.standard.set(false, forKey: "enabled") }
        else { start(prompt: true) }
    }
    func start(prompt: Bool) {
        guard tap == nil else { return }
        guard AXIsProcessTrusted() else {
            if prompt { requestAccess(); store.error = "Разрешите ConText управление в «Конфиденциальность и безопасность» → «Универсальный доступ». Затем включите подстановку ещё раз." }
            return
        }
        let events: [CGEventType] = [.keyDown, .keyUp, .flagsChanged, .leftMouseDown, .rightMouseDown, .otherMouseDown]
        let mask = events.reduce(CGEventMask(0)) { $0 | (CGEventMask(1) << $1.rawValue) }
        guard let port = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap,
                    options: .defaultTap, eventsOfInterest: mask, callback: { _, type, event, info in
            guard let info else { return Unmanaged.passUnretained(event) }
            let instance = Unmanaged<Expansion>.fromOpaque(info).takeUnretainedValue()
            return instance.handle(type, event) ? nil : Unmanaged.passUnretained(event)
        }, userInfo: Unmanaged.passUnretained(self).toOpaque()) else {
            store.error = "macOS не разрешила обработку клавиш. Проверьте универсальный доступ и мониторинг ввода, затем перезапустите ConText."
            return
        }
        tap = port
        source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, port, 0)
        CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
        CGEvent.tapEnable(tap: port, enable: true)
        store.running = true
        UserDefaults.standard.set(true, forKey: "enabled")
    }
    func stop() {
        reset(); held.removeAll(); lease.restore()
        if let source { CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes) }
        if let tap { CFMachPortInvalidate(tap) }
        source = nil; tap = nil; store.running = false
    }
    func wake() {
        let active = tap != nil
        stop()
        if active { start(prompt: false) }
    }
    func reset() {
        pending?.cancel(); pending = nil; matcher.reset()
        menu?.orderOut(nil); menu = nil; options.rows = []
        shortcut = nil; destination = nil
    }
    private func handle(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            reset(); held.removeAll()
            if let tap { CGEvent.tapEnable(tap: tap, enable: true) }
            return false
        }
        guard !asking, event.getIntegerValueField(.eventSourceUserData) != eventTag else { return false }
        let code = Int(event.getIntegerValueField(.keyboardEventKeycode))
        if type == .keyUp { return held.remove(code) != nil }
        if type == .keyDown, held.contains(code), code != 125, code != 126 { return true }
        if type == .flagsChanged { return false }
        if type != .keyDown {
            if let menu, menu.frame.contains(NSEvent.mouseLocation) { return false }
            reset(); return false
        }
        guard !IsSecureEventInputEnabled(), let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier,
              pid != getpid(), event.flags.intersection([.maskCommand, .maskControl]).isEmpty else {
            reset(); return false
        }
        if pid != lastPID { reset(); lastPID = pid }
        if menu == nil && event.getIntegerValueField(.keyboardEventAutorepeat) != 0 {
            reset(); return false
        }
        if menu != nil {
            switch code {
            case 125, 126:
                let count = options.rows.count
                if count > 0 { options.index = (options.index + (code == 125 ? 1 : -1) + count) % count }
            case 36, 76: select(options.index)
            case 53: reset()
            default: reset(); return false
            }
            held.insert(code)
            return true
        }
        pending?.cancel(); pending = nil
        let ch: Character
        switch code {
        case 36, 76: ch = "\r"
        case 48: ch = "\t"
        default:
            guard let value = NSEvent(cgEvent: event)?.characters, value.count == 1,
                  let c = value.first, c.unicodeScalars.allSatisfy({ $0.value >= 32 && $0.value != 127 && !(0xf700...0xf8ff).contains($0.value) })
            else { reset(); return false }
            ch = c
        }
        guard var hit = matcher.feed(ch) else { return false }
        let consume = ch == "\r" || ch == "\t"
        if consume { hit.typed.removeLast(); held.insert(code) }
        let match = hit
        let work = DispatchWorkItem { [weak self] in self?.matched(match, pid: pid) }
        pending = work
        DispatchQueue.main.asyncAfter(deadline: .now() + (hit.wait && !consume ? 0.22 : 0.018), execute: work)
        return consume
    }
    private func matched(_ hit: Match, pid: pid_t) {
        matcher.reset()
        guard let target = Destination.current(pid) else { return }
        shortcut = hit; destination = target
        if hit.items.count > 1 { show(hit.items) }
        else if let s = hit.items.first { choose(s) }
    }
    private func show(_ rows: [Snippet]) {
        guard !rows.isEmpty else { reset(); return }
        options.index = 0; options.rows = rows
        options.choose = { [weak self] i in self?.select(i) }
        let pointer = NSEvent.mouseLocation
        let screen = NSScreen.screens.first { $0.frame.contains(pointer) } ?? NSScreen.main
        guard let frame = screen?.visibleFrame else { reset(); return }
        let w = min(420, frame.width), h = min(frame.height, 16 + CGFloat(min(8, rows.count)) * 36)
        let near = UserDefaults.standard.bool(forKey: "nearPointer")
        let x = near ? pointer.x + 10 : frame.midX - w / 2
        let y = near ? pointer.y - h - 8 : frame.midY - h / 2
        let rect = NSRect(x: max(frame.minX, min(x, frame.maxX - w)), y: max(frame.minY, min(y, frame.maxY - h)), width: w, height: h)
        menu?.orderOut(nil)
        let panel = NSPanel(contentRect: rect, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        panel.contentView = NSHostingView(rootView: ChoicesView(model: options))
        panel.level = .popUpMenu
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.hidesOnDeactivate = false
        panel.hasShadow = true
        panel.orderFrontRegardless()
        menu = panel
    }
    private func select(_ index: Int) {
        guard options.rows.indices.contains(index) else { return }
        let item = options.rows[index]
        DispatchQueue.main.async { [weak self] in self?.choose(item) }
    }
    private func choose(_ s: Snippet) {
        guard let hit = shortcut, let target = destination, target.valid else { reset(); return }
        if s.folder { show(matcher.children[s.id] ?? []); return }
        reset()
        var prompted = false
        do {
            asking = true
            defer { asking = false }
            let (text, left) = try Fields.render(s, clipboard: { self.lease.userText() }) { f in
                prompted = true; NSApp.activate(ignoringOtherApps: true)
                return try askField(f)
            }
            guard !text.isEmpty else { return }
            let work = DispatchWorkItem { [weak self] in
                guard let self, self.tap != nil else { return }
                insertText(text + hit.suffix, removing: hit.typed, left: left > 0 ? left + hit.suffix.count : 0,
                           target: target, lease: self.lease)
            }
            if prompted {
                NSRunningApplication(processIdentifier: target.pid)?.activate(options: .activateIgnoringOtherApps)
                pending = work
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.12, execute: work)
            } else { work.perform() }
        } catch {
            if prompted { NSRunningApplication(processIdentifier: target.pid)?.activate(options: .activateIgnoringOtherApps) }
            if !(error is Cancelled) { store.error = error.localizedDescription }
        }
    }
}
