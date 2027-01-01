using System.IO.Compression;
using System.Reflection;
using System.Text.RegularExpressions;

namespace ConText.Core;

public static class UpdateFiles
{
    public const string Inventory = "ConText.files.txt";
    const string Prefix = "ConText Portable/";
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Required = ["ConText.exe", "ConText.dll", "ConText.Core.dll", "ConText.runtimeconfig.json", "ConText.deps.json", Inventory];

    static void Validate(string name)
    {
        // Only shipped program files. No traversal, links, drive names, alternate
        // streams, user data, installer flags or custom sound/theme directories.
        if (name.Length is 0 or > 200 || name.Contains("..", StringComparison.Ordinal) ||
            !Regex.IsMatch(name, @"\A(?:[A-Za-z0-9_][A-Za-z0-9_.+-]*\.dll|(?:ConText|createdump)\.exe|ConText\.(?:deps|runtimeconfig)\.json|ConText\.files\.txt|(?:README|TESTING|ATEXT|ARCHITECTURE|DEPENDENCIES)\.md|(?:ru|en)/[A-Za-z0-9_.+-]+\.resources\.dll|Licenses/[A-Za-z0-9_.+-]+\.(?:txt|TXT))\z",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) throw new InvalidDataException();
        var stem = name.Split('/')[^1].Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "AUX" or "PRN" or "NUL" || Regex.IsMatch(stem,"^(LPT|COM)[0-9]$")) throw new InvalidDataException();
    }
    static string PathIn(string root, string name)
    {
        Validate(name);
        string path = root;
        foreach (string segment in name.Split('/'))
        {
            path = Path.Combine(path, segment);
            if ((File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Unexpected link");
        }
        return path;
    }
    public static HashSet<string> Files(string root)
    {
        var items = File.ReadAllLines(PathIn(root, Inventory));
        var paths = new HashSet<string>(Names);
        if (items.Length > 1200) throw new InvalidDataException();
        foreach (var name in items)
            if (!paths.Add(name) || !File.Exists(PathIn(root, name))) throw new InvalidDataException();
        if (Required.Any(f => !paths.Contains(f))) throw new InvalidDataException();
        return paths;
    }
    public static void Extract(string archive, string destination, string version, CancellationToken token)
    {
        if (Directory.Exists(destination)) throw new IOException();
        Directory.CreateDirectory(destination);
        using var zip = ZipFile.OpenRead(archive);
        long budget = 512L << 20;
        var seen = new HashSet<string>(Names);
        if (zip.Entries.Count > 1300) throw new InvalidDataException();
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.FullName.StartsWith(Prefix, StringComparison.Ordinal)) throw new InvalidDataException();
            var name = entry.FullName[Prefix.Length..];
            if (entry.Name.Length == 0) continue; // No directory entries are extracted.
            if (!seen.Add(name) || (budget -= entry.Length) < 0 || (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                throw new InvalidDataException();
            var path = PathIn(destination, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var input = entry.Open();
            long left = entry.Length;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                if ((left -= read) < 0) throw new InvalidDataException();
                file.Write(buffer, 0, read);
            }
            if (left != 0) throw new InvalidDataException();
        }
        if (!Files(destination).SetEquals(seen) ||
            AssemblyName.GetAssemblyName(Path.Combine(destination,"ConText.dll")).Version?.ToString(3) != version.Split('+')[0])
            throw new InvalidDataException();
    }

    // The helper runs from incoming, so the live installation is unlocked.
    // Back up before the first modification. All renames stay on one volume.
    public static void Install(string root, string session, Func<bool> launchAndConfirm)
    {
        string source = Path.Combine(session, "incoming"), backup = Path.Combine(session, "backup");
        var current = Files(root);
        var proposed = Files(source);
        if (Directory.Exists(backup)) throw new IOException();
        foreach (var name in proposed)
        {
            string path = PathIn(root, name);
            if (!current.Contains(name) && (File.Exists(path) || Directory.Exists(path)))
                throw new IOException("Unexpected file");
        }
        foreach (string name in current)
        {
            string dest = PathIn(backup, name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(PathIn(root, name), dest);
        }
        var applied = new List<string>();
        string temp = Path.Combine(session, "swap.tmp");
        try
        {
            File.WriteAllText(Path.Combine(session,"started"), "ok");
            foreach (string name in proposed.OrderBy(n => n == "ConText.exe"))
            {
                string dest = PathIn(root, name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(PathIn(source, name), temp, true);
                File.Move(temp, dest, current.Contains(name));
                applied.Add(name);
            }
            foreach (string name in current.Except(proposed, Names))
            {
                File.Delete(PathIn(root, name));
                applied.Add(name);
            }
            if (!launchAndConfirm()) throw new IOException("Startup failed");
            // Once the new process is healthy no cleanup failure can undo it.
            try { File.WriteAllText(Path.Combine(session,"complete"),"ok"); } catch (Exception ex) { System.Diagnostics.Trace.TraceWarning("Update marker {0}",ex.HResult); }
        }
        catch (TimeoutException) { throw; } // Never roll back under a still-running copy.
        catch
        {
            bool failed = false;
            foreach (string name in applied.AsEnumerable().Reverse())
            {
                try
                {
                    string dest = PathIn(root, name);
                    if (!current.Contains(name)) File.Delete(dest);
                    else
                    {
                        File.Copy(PathIn(backup, name), temp, true);
                        File.Move(temp, dest, true);
                    }
                }
                catch { failed = true; }
            }
            if (failed) throw new IOException("Recovery required");
            File.WriteAllText(Path.Combine(session,"rolled-back"),"ok");
            throw;
        }
    }
}
