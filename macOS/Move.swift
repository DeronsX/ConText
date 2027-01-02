import SwiftUI
import UniformTypeIdentifiers

enum DropSlot: Equatable {
    case before, inside, after
    static func at(_ fraction: CGFloat, folder: Bool) -> Self {
        if folder && (0.28...0.72).contains(fraction) { return .inside }
        return fraction < 0.5 ? .before : .after
    }
}

extension Library {
    func outline(parent: String? = nil) -> [(Snippet, Int)] {
        let groups = Dictionary(grouping: entries.sorted { $0.order < $1.order }, by: \.parent)
        var result: [(Snippet, Int)] = []
        func visit(_ parent: String?, _ depth: Int) {
            for row in groups[parent] ?? [] {
                result.append((row, depth))
                if row.folder { visit(row.id, depth + 1) }
            }
        }
        visit(parent, 0)
        return result
    }
    func moving(_ source: String, relativeTo target: String, at slot: DropSlot) throws -> Library {
        let map = byID
        guard var item = map[source], let anchor = map[target], source != target,
              slot != .inside || anchor.folder else { throw Invalid("Недопустимое место перемещения.") }
        let newParent = slot == .inside ? target : anchor.parent
        var current = newParent, depth = 0
        while let id = current {
            guard id != source else { throw Invalid("Раздел нельзя вложить в самого себя или его подраздел.") }
            depth += 1
            current = map[id]?.parent
        }
        if item.folder && depth + (outline(parent: source).map { $0.1 + 1 }.max() ?? 0) > 128 {
            throw Invalid("Максимальная вложенность разделов превышена.")
        }
        let previous = item.parent
        item.raw["Parent"] = newParent
        var data = self
        var siblings = entries.filter { $0.parent == newParent && $0.id != source }.sorted { $0.order < $1.order }
        var index = siblings.count
        if slot != .inside {
            guard let position = siblings.firstIndex(where: { $0.id == target }) else { throw Invalid("Раздел изменился.") }
            index = position + (slot == .after ? 1 : 0)
        }
        siblings.insert(item, at: index)
        var order = Dictionary(uniqueKeysWithValues: siblings.enumerated().map { ($1.id, $0) })
        if previous != newParent {
            let old = entries.filter { $0.parent == previous && $0.id != source }.sorted { $0.order < $1.order }
            for (i, row) in old.enumerated() { order[row.id] = i }
        }
        for i in data.entries.indices {
            if data.entries[i].id == source { data.entries[i] = item }
            if let n = order[data.entries[i].id] { data.entries[i].raw["Order"] = n }
        }
        return data
    }
}

private let rowType = "com.deronsx.context.library-row"
private let rowHeight: CGFloat = 36
private struct RowTarget: DropDelegate {
    let store: Store
    let row: Snippet
    @Binding var mark: DropSlot?
    func validateDrop(info: DropInfo) -> Bool {
        store.dragged != nil && !store.blocked.contains(row.id) && info.hasItemsConforming(to: [rowType])
    }
    func dropEntered(info: DropInfo) { mark = .at(info.location.y / rowHeight, folder: row.folder) }
    func dropUpdated(info: DropInfo) -> DropProposal? {
        let slot = DropSlot.at(info.location.y / rowHeight, folder: row.folder)
        if mark != slot { mark = slot }
        return DropProposal(operation: .move)
    }
    func dropExited(info: DropInfo) { mark = nil }
    func performDrop(info: DropInfo) -> Bool {
        defer { mark = nil; store.dragged = nil; store.blocked = [] }
        guard validateDrop(info: info), let source = store.dragged else { return false }
        let slot = DropSlot.at(info.location.y / rowHeight, folder: row.folder)
        do {
            try store.commit(store.library.moving(source, relativeTo: row.id, at: slot))
            store.selection = source
            return true
        } catch { store.error = error.localizedDescription; return false }
    }
}

struct LibraryRow: View {
    let store: Store
    let row: Snippet
    let depth: Int
    @State private var mark: DropSlot?
    var body: some View {
        HStack {
            if row.folder { Image(systemName: "folder.fill").foregroundStyle(accent) }
            Text(row.title).lineLimit(1)
            Spacer()
            if let key = row.keys.first {
                Text(key).lineLimit(1).padding(.horizontal, 7).padding(.vertical, 3)
                    .background(.primary.opacity(0.09), in: RoundedRectangle(cornerRadius: 6))
            }
        }
        .padding(.leading, CGFloat(min(depth, 7)) * 13 + 5).padding(.trailing, 5)
        .font(.system(size: 14, weight: .medium)).opacity(row.enabled ? 1 : 0.55)
        .frame(maxWidth: .infinity, minHeight: rowHeight, maxHeight: rowHeight)
        .contentShape(Rectangle())
        .background {
            if mark == .inside {
                RoundedRectangle(cornerRadius: 7).fill(accent.opacity(0.24))
                    .overlay(RoundedRectangle(cornerRadius: 7).stroke(accent, lineWidth: 2))
            }
        }
        .overlay(alignment: mark == .before ? .top : .bottom) {
            if mark == .before || mark == .after {
                Capsule().fill(accent).frame(height: 3)
                    .overlay(alignment: .leading) { Circle().fill(accent).frame(width: 6, height: 6) }
            }
        }
        .onDrag {
            store.dragged = row.id
            store.blocked = store.library.descendants(row.id)
            let item = NSItemProvider()
            item.registerDataRepresentation(forTypeIdentifier: rowType, visibility: .ownProcess) { completion in
                completion(Data(row.id.utf8), nil)
                return nil
            }
            return item
        }
        .onDrop(of: [rowType], delegate: RowTarget(store: store, row: row, mark: $mark))
        .contextMenu {
            Button("Изменить") { store.editing = row }
            Button("Удалить…") { store.remove(row) }
        }
    }
}

func testMovement(_ store: Store) throws {
    let a = Snippet.new("A", folder: true)
    let b = Snippet.new("B", folder: true, order: 1)
    let c = Snippet.new("C", folder: true, parent: a.id)
    let x = Snippet.new("X", key: "zx", text: "reply", parent: c.id)
    let library = Library(entries: [a,b,c,x])
    guard DropSlot.at(0.1, folder: true) == .before,
          DropSlot.at(0.5, folder: true) == .inside,
          DropSlot.at(0.85, folder: true) == .after,
          DropSlot.at(0.6, folder: false) == .after else { throw Invalid("drop zones") }
    let down = try library.moving(a.id, relativeTo: b.id, at: .after)
    let up = try down.moving(a.id, relativeTo: b.id, at: .before)
    guard down.outline().map({ $0.0.name }) == ["B","A","C","X"],
          up.outline().map({ $0.0.name }) == ["A","C","X","B"] else { throw Invalid("row order") }
    if (try? up.moving(a.id, relativeTo: c.id, at: .inside)) != nil { throw Invalid("cycle") }
    let child = try up.moving(x.id, relativeTo: b.id, at: .inside)
    let nested = try child.moving(a.id, relativeTo: b.id, at: .inside)
    try store.commit(nested)
    let reopened = try Library.read(store.file)
    guard reopened.byID[x.id]?.parent == b.id, reopened.byID[a.id]?.parent == b.id,
          reopened.byID[c.id]?.parent == a.id, Matcher(reopened).children[b.id]?.map(\.id) == [x.id, a.id]
    else { throw Invalid("saved destination") }
    print("PASS insertion lines, folder drop, cycle guard, persisted menu order")
}
