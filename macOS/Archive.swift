import Foundation

enum Archive {
    // Conversion runs on demand. No managed runtime is loaded by the input monitor.
    static func convert(_ src: URL, to url: URL) throws {
        #if arch(arm64)
        let cpu = "arm64"
        #else
        let cpu = "x64"
        #endif
        let fm = FileManager.default
        let scratch = fm.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try fm.createDirectory(at: scratch, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: scratch) }
        let temp = scratch.appendingPathComponent("converted." + url.pathExtension.lowercased())
        let task = Process()
        task.executableURL = Bundle.main.resourceURL?.appendingPathComponent("Exchange-" + cpu + "/ConTextExchange")
        task.arguments = [src.path, temp.path]
        task.standardError = FileHandle.nullDevice
        task.standardOutput = FileHandle.nullDevice
        try task.run()
        task.waitUntilExit()
        guard task.terminationStatus == 0 else {
            if task.terminationStatus == 3 {
                throw Invalid("Поля или сокращения нельзя перенести без потерь. Выберите формат ConText (.context).")
            }
            throw Invalid("Не удалось преобразовать .atext. Поддерживаются обычные файлы без пароля. Для сложных полей используйте .context.")
        }
        try Data(contentsOf: temp).write(to: url, options: .atomic)
    }
    static func read(_ url: URL) throws -> Library {
        if url.pathExtension.lowercased() != "atext" { return try Library.read(url) }
        let tmp = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString + ".context")
        defer { try? FileManager.default.removeItem(at: tmp) }
        try convert(url, to: tmp)
        return try Library.read(tmp)
    }
}
