import Cocoa
import SwiftUI

final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    var store: Store!
    var window: NSWindow!
    var status: NSStatusItem!
    let testing = CommandLine.arguments.contains("--self-test")
    func applicationDidFinishLaunching(_ notification: Notification) {
        let fm = FileManager.default
        let base = testing ? fm.temporaryDirectory.appendingPathComponent(UUID().uuidString) :
            fm.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("ConText")
        store = Store(at: base)
        let menu = NSMenu()
        func submenu(_ title: String, items: [(String, Selector, String)]) {
            let child = NSMenu(title: title)
            for (name, action, key) in items { child.addItem(withTitle: name, action: action, keyEquivalent: key) }
            menu.addItem(withTitle: title, action: nil, keyEquivalent: "").submenu = child
        }
        submenu("ConText", items: [("О ConText", #selector(NSApplication.orderFrontStandardAboutPanel(_:)), ""),
            ("Скрыть", #selector(NSApplication.hide(_:)), "h"), ("Завершить ConText", #selector(NSApplication.terminate(_:)), "q")])
        submenu("Правка", items: [("Отменить", Selector(("undo:")), "z"), ("Повторить", Selector(("redo:")), "Z"),
            ("Вырезать", #selector(NSText.cut(_:)), "x"), ("Копировать", #selector(NSText.copy(_:)), "c"),
            ("Вставить", #selector(NSText.paste(_:)), "v"), ("Выделить всё", #selector(NSText.selectAll(_:)), "a")])
        submenu("Окно", items: [("Свернуть", #selector(NSWindow.performMiniaturize(_:)), "m"),
                                ("Закрыть", #selector(NSWindow.performClose(_:)), "w")])
        NSApp.mainMenu = menu
        let view = NSHostingView(rootView: MainView(store: store))
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 960, height: 640),
                          styleMask: [.titled, .resizable, .closable, .miniaturizable], backing: .buffered, defer: false)
        window.title = "ConText"
        window.contentView = view
        window.delegate = self
        window.isReleasedWhenClosed = false
        window.center()
        if testing {
            do {
                defer { try? fm.removeItem(at: base) }
                print("Checking window and library")
                view.layoutSubtreeIfNeeded()
                try selfTest(store)
                print("PASS macOS window, library, triggers, fields, pasteboard")
            } catch { print("FAIL \(error)"); exit(1) }
            exit(0)
        }
        window.setFrameAutosaveName("ConText")
        status = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        status.button?.image = NSImage(systemSymbolName: "text.bubble", accessibilityDescription: "ConText")
        let popup = NSMenu()
        for (text, action) in [("Открыть ConText", #selector(show)), ("Включить или приостановить", #selector(toggle)),
                                ("Завершить ConText", #selector(quit))] {
            popup.addItem(withTitle: text, action: action, keyEquivalent: "").target = self
        }
        status.menu = popup
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(wake),
            name: NSWorkspace.didWakeNotification, object: nil)
        NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(deactivated),
            name: NSWorkspace.didDeactivateApplicationNotification, object: nil)
        show()
        if UserDefaults.standard.bool(forKey: "enabled") { store.input.start(prompt: false) }
    }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool { show(); return true }
    func applicationWillTerminate(_ notification: Notification) { store.input.stop() }
    @objc func wake() { store.input.wake() }
    @objc func deactivated(_ n: Notification) {
        if let application = n.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication,
           application.processIdentifier != getpid() { store.input.reset() }
    }
    @objc func show() { window.makeKeyAndOrderFront(nil); NSApp.activate(ignoringOtherApps: true) }
    @objc func toggle() { store.input.toggle() }
    @objc func quit() { NSApp.terminate(nil) }
}

func selfTest(_ store: Store) throws {
    func check(_ ok: Bool, _ message: String) throws { if !ok { throw Invalid(message) } }
    let export = store.folder.appendingPathComponent("sample.atext")
    print("Checking archive export")
    try Archive.convert(store.file, to: export)
    let imported = try Archive.read(export)
    try check(imported.entries.map(\.id) == store.library.entries.map(\.id) &&
              imported.entries.map(\.keys) == store.library.entries.map(\.keys) &&
              imported.entries.map(\.text) == store.library.entries.map(\.text), "archive roundtrip")
    print("PASS .context to .atext to .context")
    try testMovement(store)
    var lib = Library.example()
    let portable = Snippet.new("Тест полей", key: "п1", text: "{{field:Имя}} {{list:Ответ|Да|Нет}} {{field:Имя}}")
    let fieldsLibrary = Library(entries: [portable])
    let source = store.folder.appendingPathComponent("fields.context")
    try fieldsLibrary.write(source)
    try Archive.convert(source, to: export)
    let fieldsBack = try Archive.read(export)
    try check(fieldsBack.entries.first?.fields.count == 2 &&
              fieldsBack.entries.first?.displayText == "‹Имя› ‹Ответ› ‹Имя›", "field export")
    print("PASS archive field mapping and repeat use")
    let word = Snippet.new("Приветствие", key: "здр", text: "Привет!")
    var space = Snippet.new("По пробелу", key: "VPN", text: "Сеть")
    space.raw["Trigger"] = 1; space.raw["Keep"] = true
    var sample = Snippet.new("Поля", key: "поле")
    let id = UUID().uuidString.lowercased()
    let token = "{{ct:" + id.replacingOccurrences(of: "-", with: "") + "}}"
    sample.raw["Text"] = token + "{{cursor}} " + token + "{{clip}}"
    sample.raw["Fields"] = [["Id": id, "Name": "Список", "Kind": 2, "Choices": ["А", "Б"]]]
    lib.entries += [word, space, sample]
    try store.commit(lib)
    let read = try Library.read(store.file)
    try check(read.entries.count == 6 && read.entries.last?.fields.count == 1, "roundtrip")
    let matcher = Matcher(read)
    func hits(_ value: String) -> [Match] {
        matcher.reset()
        return value.compactMap { matcher.feed($0) }
    }
    try check(hits("поздравляю").isEmpty && hits("Здр").isEmpty && hits(" здр").first?.items.first?.id == word.id, "case and boundary")
    try check(hits("vpn ").isEmpty && hits("VPN ").first?.suffix == " ", "delimiter")
    try check(hits(";пр").first?.items.first?.folder == true && matcher.children[lib.entries[0].id]?.count == 2, "section")
    matcher.reset()
    _ = matcher.feed("з", now: 1); _ = matcher.feed("д", now: 2)
    try check(matcher.feed("р", now: 50000) == nil, "expiry")
    _ = matcher.feed(" ", now: 50001); _ = matcher.feed("з", now: 90000); _ = matcher.feed("д", now: 90001)
    try check(matcher.feed("р", now: 90002) != nil, "idle")
    var asked = 0
    let rendered = try Fields.render(sample, clipboard: { "wrong" }, ask: { _ in asked += 1; return "Б" })
    try check(rendered.0 == "Б Б" && rendered.1 == 2 && asked == 1, "field reuse")
    print("Checking private pasteboard")
    let pb = NSPasteboard.withUniqueName()
    defer { pb.releaseGlobally() }
    let lease = PasteboardLease(pb)
    pb.clearContents(); pb.setString("old", forType: .string)
    try check(lease.publish("first") && lease.publish("second") && lease.userText() == "old", "burst")
    lease.restore()
    try check(pb.string(forType: .string) == "old", "restore")
    try check(lease.publish("template"), "publish")
    pb.clearContents(); pb.setString("user", forType: .string)
    try check(!lease.ownsPayload, "newer copy detected before sending")
    lease.restore()
    try check(pb.string(forType: .string) == "user", "newer copy")
}

let app = NSApplication.shared
let delegate = AppDelegate()
app.setActivationPolicy(delegate.testing ? .prohibited : .regular)
app.delegate = delegate
if delegate.testing {
    // Run the same setup without waiting for Finder to activate a headless test process.
    delegate.applicationDidFinishLaunching(Notification(name: NSApplication.didFinishLaunchingNotification))
    exit(1)
}
app.run()
