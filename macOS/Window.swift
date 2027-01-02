import AppKit
import SwiftUI
import UniformTypeIdentifiers

let accent = Color(red: 0.52, green: 0.35, blue: 0.94)

final class Store: ObservableObject {
    @Published var library = Library()
    @Published var selection: String?
    @Published var section: String?
    @Published var editing: Snippet?
    @Published var query = ""
    @Published var running = false
    @Published var error: String?
    private var readOnly = false
    let folder: URL
    var file: URL { folder.appendingPathComponent("library.context") }
    lazy var input = Expansion(self)
    init(at directory: URL) {
        folder = directory
        let fm = FileManager.default
        do {
            try fm.createDirectory(at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
            if fm.fileExists(atPath: file.path) {
                library = try Library.read(file)
            } else {
                library = .example()
                try library.write(file)
            }
            selection = library.entries.first(where: { !$0.folder })?.id
        } catch {
            readOnly = true
            self.error = "Библиотеку не удалось открыть. Исходный файл сохранён. " + error.localizedDescription
        }
    }
    var folders: [Snippet] { library.entries.filter(\.folder) }
    var selected: Snippet? { library.entries.first { $0.id == selection } }
    var rows: [Snippet] {
        let allowed = section.map { library.descendants($0) }
        return library.entries.filter { s in
            (allowed == nil || allowed!.contains(s.id)) && s.id != section &&
                (query.isEmpty || ([s.name, s.text] + s.keys).contains { $0.localizedCaseInsensitiveContains(query) })
        }
    }
    func commit(_ data: Library) throws {
        guard !readOnly else { throw Invalid("Сначала восстановите исходную библиотеку из резервной копии.") }
        let previous = folder.appendingPathComponent("previous.context")
        try library.write(previous)
        try data.write(file)
        library = data
        input.update()
    }
    func save(_ s: Snippet) throws {
        var data = library
        if let i = data.entries.firstIndex(where: { $0.id == s.id }) { data.entries[i] = s }
        else { data.entries.append(s) }
        try commit(data)
        query = ""
        if s.folder { section = s.id; selection = nil }
        else { section = s.parent; selection = s.id }
    }
    func remove(_ s: Snippet) {
        let ids = library.descendants(s.id)
        let prompt = NSAlert()
        prompt.messageText = "Удалить «\(s.title)»?"
        prompt.informativeText = "Записей вместе с вложенными элементами — \(ids.count)."
        prompt.addButton(withTitle: "Отмена")
        prompt.addButton(withTitle: "Удалить")
        guard prompt.runModal() == .alertSecondButtonReturn else { return }
        var data = library
        data.entries.removeAll { ids.contains($0.id) }
        do {
            try commit(data)
            selection = nil
            if let section, ids.contains(section) { self.section = nil }
        } catch { self.error = error.localizedDescription }
    }
    func load() {
        let p = NSOpenPanel()
        p.allowedContentTypes = [UTType(filenameExtension: "atext") ?? .data, .json, UTType(filenameExtension: "context") ?? .data]
        guard p.runModal() == .OK, let url = p.url else { return }
        do {
            let data = try Archive.read(url)
            let a = NSAlert()
            a.messageText = "Заменить библиотеку?"
            a.informativeText = "Записей в файле — \(data.entries.count). Текущая библиотека сохранится в копии before-import.context."
            a.addButton(withTitle: "Отмена")
            a.addButton(withTitle: "Импортировать")
            guard a.runModal() == .alertSecondButtonReturn else { return }
            try library.write(folder.appendingPathComponent("before-import.context"))
            try commit(data)
            query = ""; section = nil; selection = nil
        } catch { self.error = error.localizedDescription }
    }
    func export(archive: Bool = false) {
        let p = NSSavePanel()
        p.nameFieldStringValue = archive ? "ConText.atext" : "ConText.context"
        p.allowedContentTypes = [UTType(filenameExtension: archive ? "atext" : "context") ?? .data]
        if archive { p.message = "Для переноса в aText. Настройки и горячие клавиши ConText сохраняются только в .context." }
        guard p.runModal() == .OK, let url = p.url else { return }
        do {
            if archive { try Archive.convert(file, to: url) }
            else { try library.write(url) }
        } catch { self.error = error.localizedDescription }
    }
    func create(_ folder: Bool) {
        editing = .new("", folder: folder, parent: section, order: library.entries.count)
    }
    func copy(_ s: Snippet) {
        do {
            let (text, _) = try Fields.render(s, clipboard: { self.input.userText() }, ask: askField)
            guard !text.isEmpty else { return }
            let pb = NSPasteboard.general
            pb.clearContents()
            pb.setString(text, forType: .string)
        } catch is Cancelled { } catch { self.error = error.localizedDescription }
    }
}

struct Editor: View {
    @ObservedObject var store: Store
    let item: Snippet
    @State private var name: String
    @State private var aliases: String
    @State private var bodyText: String
    @State private var parent: String?
    @State private var on: Bool
    @State private var trigger: Int
    @State private var message = ""
    init(store: Store, item: Snippet) {
        self.store = store
        self.item = item
        _name = State(initialValue: item.name)
        _aliases = State(initialValue: item.keys.joined(separator: ", "))
        _bodyText = State(initialValue: item.text)
        _parent = State(initialValue: item.parent)
        _on = State(initialValue: item.enabled)
        _trigger = State(initialValue: item.trigger)
    }
    func save() {
        var s = item
        let clean = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard item.folder ? !clean.isEmpty : !bodyText.isEmpty else {
            message = item.folder ? "Введите название раздела." : "Добавьте текст шаблона."; return
        }
        let keys = aliases == item.keys.joined(separator: ", ") ? item.keys :
            aliases.split(separator: ",").map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
        guard keys.count <= 256, keys.allSatisfy({ $0.utf16.count <= 256 }), bodyText.utf16.count <= 4000000 else {
            message = "Слишком длинный текст или сокращение."; return
        }
        if let parent, store.library.descendants(item.id).contains(parent) {
            message = "Проверьте родительский раздел."; return
        }
        s.raw["Parent"] = parent
        s.raw["Name"] = clean
        s.raw["Keys"] = keys
        s.raw["Enabled"] = on
        s.raw["Trigger"] = trigger
        if item.text != bodyText {
            s.raw["Text"] = bodyText
            s.raw.removeValue(forKey: "Html"); s.raw.removeValue(forKey: "Rtf")
            s.raw["BodyEdited"] = true
            s.raw["Fields"] = item.fields.filter {
                let token = ($0["Id"] as? String ?? "").lowercased().replacingOccurrences(of: "-", with: "")
                return bodyText.lowercased().contains("{{ct:" + token + "}}")
            }
        }
        do { try store.save(s); store.editing = nil } catch { message = error.localizedDescription }
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Image(systemName: item.folder ? "folder" : "text.alignleft").foregroundStyle(accent)
                Text(item.folder ? "Раздел" : "Шаблон").font(.title2.bold())
                Spacer()
                Toggle("Активен", isOn: $on).toggleStyle(.switch)
            }
            TextField("Название", text: $name)
            TextField("Сокращения через запятую", text: $aliases)
            Picker("Раздел", selection: $parent) {
                Text("Без раздела").tag(String?.none)
                let blocked = store.library.descendants(item.id)
                ForEach(store.folders.filter { !blocked.contains($0.id) }) { f in
                    Text(f.title).tag(Optional(f.id))
                }
            }
            Picker("Подстановка", selection: $trigger) {
                Text("Сразу").tag(0); Text("По пробелу").tag(1)
                Text("По Enter").tag(2); Text("По Tab").tag(3)
                if trigger >= 4 { Text(trigger == 4 ? "Разделитель из файла" : "Горячая клавиша Windows").tag(trigger) }
            }
            if !item.folder {
                TextEditor(text: $bodyText).font(.system(size: 15)).frame(height: 205)
                    .padding(8).background(.background, in: RoundedRectangle(cornerRadius: 8))
                Menu("Добавить поле") {
                    Button("Текст") { bodyText += "{{field:Имя}}" }
                    Button("Список") { bodyText += "{{list:Выбор|Первый|Второй}}" }
                    Button("Дата") { bodyText += "{{date}}" }
                    Button("Время") { bodyText += "{{time}}" }
                    Button("Курсор") { bodyText += "{{cursor}}" }
                }.fixedSize()
            }
            if !message.isEmpty { Text(message).foregroundStyle(.red) }
            HStack {
                Spacer()
                Button("Отмена") { store.editing = nil }.keyboardShortcut(.cancelAction)
                Button("Сохранить", action: save).keyboardShortcut(.defaultAction).buttonStyle(.borderedProminent)
            }
        }.textFieldStyle(.roundedBorder).controlSize(.large).padding(24).frame(width: 540).tint(accent)
    }
}

struct MainView: View {
    @ObservedObject var store: Store
    @AppStorage("nearPointer") var nearPointer = false
    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 12) {
                Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 40, height: 40)
                VStack(alignment: .leading, spacing: 1) {
                    Text("ConText").font(.title2.bold())
                    Text("1.0  by Derons").font(.caption).foregroundStyle(.secondary)
                }
                Spacer()
                Button { store.input.toggle() } label: {
                    Label(store.running ? "Подстановка активна" : "Включить подстановку",
                          systemImage: store.running ? "checkmark.circle.fill" : "play.circle.fill")
                        .foregroundStyle(store.running ? Color.green : accent)
                }
                Menu {
                    Button("Импортировать библиотеку…", action: store.load)
                    Button("Экспортировать .context…") { store.export() }
                    Button("Экспортировать .atext…") { store.export(archive: true) }
                    Button("Показать файлы") { NSWorkspace.shared.open(store.folder) }
                    Divider()
                    Picker("Меню раздела", selection: $nearPointer) {
                        Text("По центру экрана").tag(false)
                        Text("У указателя мыши").tag(true)
                    }
                    Button("Настроить доступ…") { store.input.requestAccess() }
                    Divider()
                    Button("Завершить ConText") { NSApp.terminate(nil) }
                } label: { Image(systemName: "gearshape") }.fixedSize().help("Настройки и перенос библиотеки")
            }.controlSize(.large).padding(.horizontal, 20).padding(.vertical, 14)
            Divider()
            HSplitView {
                VStack(spacing: 10) {
                    HStack {
                        Picker("Раздел", selection: $store.section) {
                            Text("Все разделы").tag(String?.none)
                            ForEach(store.folders) { Text($0.title).tag(Optional($0.id)) }
                        }.labelsHidden().onChange(of: store.section) { _ in
                            if !store.rows.contains(where: { $0.id == store.selection }) { store.selection = nil }
                        }
                        Button { store.create(true) } label: { Image(systemName: "folder.badge.plus") }.help("Новый раздел")
                    }
                    TextField("Поиск шаблонов", text: $store.query).textFieldStyle(.roundedBorder)
                    List(store.rows, selection: $store.selection) { row in
                        HStack {
                            if row.folder { Image(systemName: "folder.fill").foregroundStyle(accent) }
                            Text(row.title).lineLimit(1)
                            Spacer()
                            if let key = row.keys.first {
                                Text(key).lineLimit(1).padding(.horizontal, 7).padding(.vertical, 3)
                                    .background(.primary.opacity(0.09), in: RoundedRectangle(cornerRadius: 6))
                            }
                        }.font(.system(size: 14, weight: .medium)).padding(.vertical, 5)
                        .opacity(row.enabled ? 1 : 0.55).tag(row.id)
                        .contextMenu {
                            Button("Изменить") { store.editing = row }
                            Button("Удалить…") { store.remove(row) }
                        }
                    }.listStyle(.sidebar)
                    Button { store.create(false) } label: {
                        Label("Добавить шаблон", systemImage: "plus").frame(maxWidth: .infinity)
                    }.buttonStyle(.borderedProminent).keyboardShortcut("n")
                }.controlSize(.large).padding(14).frame(minWidth: 280, idealWidth: 330, maxWidth: 550)
                detail.frame(minWidth: 360, maxWidth: .infinity, maxHeight: .infinity)
                    .background(Color(nsColor: .textBackgroundColor))
            }
        }.frame(minWidth: 780, minHeight: 520).tint(accent)
        .sheet(item: $store.editing) { Editor(store: store, item: $0) }
        .alert("ConText", isPresented: Binding(get: { store.error != nil }, set: { if !$0 { store.error = nil } })) {
            Button("OK") { store.error = nil }
        } message: { Text(store.error ?? "") }
    }
    @ViewBuilder var detail: some View {
        if let s = store.selected {
            VStack(alignment: .leading, spacing: 16) {
                Text(s.title).lineLimit(3).font(.title2.bold())
                Text(s.keys.joined(separator: "   ")).foregroundStyle(accent).font(.headline)
                Divider()
                ScrollView {
                    Text(s.displayText).textSelection(.enabled).font(.system(size: 16)).lineSpacing(5)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                HStack {
                    Button { store.remove(s) } label: { Image(systemName: "trash") }.help("Удалить")
                    Spacer()
                    if s.folder { Button("Открыть раздел") { store.section = s.id } }
                    else { Button("Скопировать") { store.copy(s) } }
                    Button("Изменить") { store.editing = s }.buttonStyle(.borderedProminent)
                }.controlSize(.large)
            }.padding(24)
        } else {
            VStack(spacing: 14) {
                Image(systemName: "text.bubble").font(.system(size: 42)).foregroundStyle(accent)
                Text("Выберите шаблон").font(.title2.bold())
                Text("Добавьте новый ответ или перенесите библиотеку ConText в формате .context или .atext.")
                    .foregroundStyle(.secondary).multilineTextAlignment(.center).frame(maxWidth: 320)
                Button("Импортировать…", action: store.load)
            }
        }
    }
}
