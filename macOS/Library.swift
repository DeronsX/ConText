import Foundation

typealias Object = [String: Any]
struct Invalid: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}
struct Snippet: Identifiable {
    var raw: Object
    var id: String { (raw["Id"] as? String ?? "").lowercased() }
    var parent: String? { (raw["Parent"] as? String)?.lowercased() }
    var folder: Bool { raw["Folder"] as? Bool ?? false }
    var enabled: Bool { raw["Enabled"] as? Bool ?? true }
    var keys: [String] { raw["Keys"] as? [String] ?? [] }
    var name: String { raw["Name"] as? String ?? "" }
    var text: String { raw["Text"] as? String ?? "" }
    var fields: [Object] { raw["Fields"] as? [Object] ?? [] }
    var trigger: Int { raw["Trigger"] as? Int ?? 0 }
    var order: Int { raw["Order"] as? Int ?? 0 }
    var displayText: String {
        guard !fields.isEmpty else { return text }
        var result = text
        for spec in fields {
            guard let id = spec["Id"] as? String else { continue }
            let token = "{{ct:" + id.replacingOccurrences(of: "-", with: "") + "}}"
            let name = spec["Name"] as? String ?? "Поле"
            result = result.replacingOccurrences(of: token, with: "‹" + name + "›", options: .caseInsensitive)
        }
        return result
    }
    var title: String {
        if !name.isEmpty { return name }
        if let line = displayText.split(whereSeparator: \.isNewline).first {
            return String(line.prefix(160))
        }
        return keys.first ?? "Без названия"
    }
    static func new(_ name: String, folder: Bool = false, key: String = "", text: String = "",
                    parent: String? = nil, order: Int = 0) -> Snippet {
        var obj: Object = ["Id": UUID().uuidString.lowercased(), "Name": name, "Folder": folder,
                           "Keys": key.isEmpty ? [] : [key], "Text": text, "Order": order, "Enabled": true]
        obj["Parent"] = parent
        return Snippet(raw: obj)
    }
}

// Keep the original JSON for fields and Windows-only properties when exporting.
struct Library {
    var root: Object = [:]
    var entries: [Snippet] = []
    var byID: [String: Snippet] { Dictionary(uniqueKeysWithValues: entries.map { ($0.id, $0) }) }
    static func example() -> Library {
        let f = Snippet.new("Приветствия", folder: true, key: ";пр")
        return Library(entries: [f,
            .new("Начало диалога", key: ";hi", text: "Здравствуйте! Чем могу помочь?", parent: f.id),
            .new("Благодарность", key: ";сп", text: "Спасибо, что подождали!", parent: f.id, order: 1)])
    }
    static func read(_ url: URL) throws -> Library {
        let limit = 64 * 1024 * 1024
        guard let size = try url.resourceValues(forKeys: [.fileSizeKey]).fileSize, size <= limit,
              let obj = try JSONSerialization.jsonObject(with: Data(contentsOf: url)) as? Object,
              (obj["Version"] as? Int ?? 1) == 1, let rows = obj["Items"] as? [Object],
              rows.count <= 100000 else { throw Invalid("Нужна библиотека ConText в формате .context или JSON до 64 МБ.") }
        var result = Library(root: obj)
        result.root.removeValue(forKey: "Items")
        var ids = Set<String>()
        for row in rows {
            var s = Snippet(raw: row)
            guard UUID(uuidString: s.id) != nil, s.keys.count <= 256, s.keys.allSatisfy({ $0.utf16.count <= 256 }),
                  s.text.utf16.count <= 4000000, row["Name"] == nil || row["Name"] is String,
                  row["Keys"] == nil || row["Keys"] is [String], row["Text"] == nil || row["Text"] is String,
                  row["Fields"] == nil || row["Fields"] is [Object] else { throw Invalid("Повреждённая запись в библиотеке.") }
            if ids.contains(s.id) { s.raw["Id"] = UUID().uuidString.lowercased() }
            ids.insert(s.id)
            result.entries.append(s)
        }
        let all = result.byID
        for row in result.entries {
            var parent = row.parent, depth = 0
            while let p = parent {
                depth += 1
                guard let f = all[p], f.folder, depth <= 128 else { throw Invalid("Проверьте вложенность разделов.") }
                parent = f.parent
            }
        }
        return result
    }
    func write(_ url: URL) throws {
        var obj = root
        obj["Version"] = 1
        obj["Items"] = entries.map(\.raw)
        let data = try JSONSerialization.data(withJSONObject: obj, options: [.sortedKeys])
        guard data.count <= 64 * 1024 * 1024 else { throw Invalid("Библиотека больше 64 МБ.") }
        try data.write(to: url, options: .atomic)
    }
    func descendants(_ id: String) -> Set<String> {
        let children = Dictionary(grouping: entries, by: \.parent)
        var queue = [id], ids = Set<String>()
        while let next = queue.popLast() {
            if ids.insert(next).inserted { queue.append(contentsOf: (children[next] ?? []).map(\.id)) }
        }
        return ids
    }
}

struct Match {
    var items: [Snippet]
    var typed: String
    var suffix: String
    var wait: Bool
}
final class Matcher {
    private final class Node {
        var children: [Character: Node] = [:]
        var items: [Snippet] = []
    }
    private let root = Node()
    private var paths: [(Node, String)] = []
    private var boundary = true
    private var last: TimeInterval = 0
    var children: [String: [Snippet]] = [:]

    init(_ data: Library) {
        let map = data.byID
        for s in data.entries.sorted(by: { $0.order < $1.order }) where s.enabled {
            var item = s
            while let parent = item.parent.flatMap({ map[$0] }), item.enabled { item = parent }
            guard item.enabled else { continue }
            if let parent = s.parent { children[parent, default: []].append(s) }
            for key in Set(s.keys) where !key.isEmpty {
                var sequence = key
                switch s.trigger {
                case 0: break
                case 1: sequence += " "
                case 2: sequence += "\r"
                case 3: sequence += "\t"
                case 4:
                    guard let sep = s.raw["Delimiter"] as? String, sep.count == 1 else { continue }
                    sequence += sep
                default: continue
                }
                var n = root
                for ch in sequence {
                    if n.children[ch] == nil { n.children[ch] = Node() }
                    n = n.children[ch]!
                }
                n.items.append(s)
            }
        }
    }
    func reset() { paths.removeAll(); boundary = true }
    func feed(_ char: Character, now: TimeInterval = ProcessInfo.processInfo.systemUptime) -> Match? {
        if now - last > 12 { paths.removeAll() }
        last = now
        if boundary { paths.append((root, "")) }
        boundary = !(char.isLetter || char.isNumber || char == "_" ||
            char.unicodeScalars.contains { CharacterSet.nonBaseCharacters.contains($0) })
        paths = paths.compactMap { node, prefix in
            guard let next = node.children[char] else { return nil }
            return (next, prefix + String(char))
        }
        guard let (n, typed) = paths.first(where: { !$0.0.items.isEmpty }) else { return nil }
        let item = n.items[0]
        let keep = item.trigger != 0 && (item.raw["Keep"] as? Bool == true)
        return Match(items: n.items, typed: typed, suffix: keep ? String(char) : "", wait: !n.children.isEmpty)
    }
}

// Resolve each token once. Values supplied by the user are always literal.
enum Fields {
    static let pattern = try! NSRegularExpression(pattern: #"\{\{(ct|date|time|clip|cursor|include|field|list|var|if)(?::([^{}]*))?\}\}"#)
    static func render(_ item: Snippet, clipboard: () -> String, ask: (Object) throws -> String) throws -> (String, Int) {
        let src = item.text as NSString
        let matches = pattern.matches(in: item.text, range: NSRange(location: 0, length: src.length))
        var end = 0, output = "", cursor: Int?
        var values = [String: String]()
        let date = Date()
        for m in matches {
            output += src.substring(with: NSRange(location: end, length: m.range.location - end))
            end = NSMaxRange(m.range)
            let kind = src.substring(with: m.range(at: 1))
            let arg = m.range(at: 2).location == NSNotFound ? "" : src.substring(with: m.range(at: 2))
            if kind == "clip" { continue }
            if kind == "cursor" { cursor = output.count; continue }
            let f: Object
            if kind == "ct" {
                guard let found = item.fields.first(where: {
                    ($0["Id"] as? String)?.lowercased().replacingOccurrences(of: "-", with: "") == arg.lowercased()
                }) else { throw Invalid("Не найдено поле шаблона.") }
                f = found
            } else if kind == "time" || kind == "date" {
                f = ["Kind": kind == "time" ? 8 : 7, "Format": arg]
            } else if kind == "field" || kind == "list" {
                let parts = arg.components(separatedBy: "|")
                f = ["Name": parts[0], "Choices": Array(parts.dropFirst()), "Kind": kind == "list" ? 2 : 0]
            } else { throw Invalid("В этом шаблоне есть неподдерживаемые команды Windows.") }
            let key = kind + arg
            if let value = values[key] { output += value; continue }
            let value: String
            let type = f["Kind"] as? Int ?? 0
            switch type {
            case 6: value = clipboard()
            case 7, 8:
                let format = DateFormatter()
                let custom = f["Format"] as? String ?? ""
                format.dateFormat = custom.isEmpty ? (type == 7 ? "dd.MM.yyyy" : "HH:mm") : custom
                value = format.string(from: date)
            case 0...5: value = try ask(f)
            default: throw Invalid("Неизвестный тип поля.")
            }
            values[key] = value
            output += value
        }
        output += src.substring(from: end)
        return (output, cursor.map { output.count - $0 } ?? 0)
    }
}
