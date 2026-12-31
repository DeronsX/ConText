using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ConText.Core;

public sealed record ReleaseFile(long Id, string Name, long Size, string Sha256);
public sealed record Upgrade(string Version, ReleaseFile Bundle, ReleaseFile Metadata);

// Authority: GitHub's authenticated API for this fixed repository. Never trust
// a checksum from the ZIP or follow an API-provided URL with credentials.
public sealed class ReleaseFeed(HttpClient http, Func<CancellationToken,Task<string?>> getCredential)
{
    const string Api = "https://api.github.com/repos/DeronsX/ConText/releases/";
    const int MaxMeta = 512 * 1024;
    string? credential;
    public static bool Newer(string tag, string installed)
    {
        // Only stable SemVer tags participate. Build metadata has no precedence.
        static string[]? Parse(string v)
        {
            if (v.Length > 256 || !Regex.IsMatch(v,
                @"\A(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return null;
            return v.Split('+')[0].Split('.');
        }
        var a = Parse(tag.StartsWith('v') ? tag[1..] : tag);
        var b = Parse(installed);
        if (a == null || b == null) return false;
        for (int i = 0; i < 3; i++)
        {
            int diff = a[i].Length.CompareTo(b[i].Length);
            if (diff == 0) diff = string.CompareOrdinal(a[i], b[i]);
            if (diff != 0) return diff > 0;
        }
        return false;
    }
    public static Upgrade? ParseRelease(JsonElement release, string installed)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (!tag.StartsWith('v') || !Newer(tag, installed)) return null;
        ReleaseFile Asset(string name, long limit)
        {
            var file = release.GetProperty("assets").EnumerateArray().SingleOrDefault(f => f.GetProperty("name").GetString() == name);
            if (file.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            var bot = file.GetProperty("uploader");
            string digest = file.GetProperty("digest").GetString() ?? "";
            long bytes = file.GetProperty("size").GetInt64(), id = file.GetProperty("id").GetInt64();
            if (file.GetProperty("state").GetString() != "uploaded" || bytes < 1 || bytes > limit || id <= 0 ||
                bot.GetProperty("id").GetInt64() != 41898282 || bot.GetProperty("login").GetString() != "github-actions[bot]" ||
                !Regex.IsMatch(digest, @"\Asha256:[0-9a-f]{64}\z")) throw new InvalidDataException();
            return new(id, name, bytes, digest[7..]);
        }
        return new(tag[1..], Asset($"ConText-{tag}-Portable-win-x64.zip", 256L << 20), Asset("update.json", 8192));
    }
    async Task<HttpResponseMessage> Request(string endpoint, bool binary, CancellationToken token)
    {
        var url = new Uri(Api + endpoint);
        for (int n = 0; n < 4; n++)
        {
            bool api = url.Host == "api.github.com";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("ConText-Update/1");
            request.Headers.Accept.ParseAdd(binary ? "application/octet-stream" : "application/vnd.github+json");
            if (api && credential != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (api && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    if (credential != null) throw new UnauthorizedAccessException();
                    credential = await getCredential(token).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(credential)) throw new UnauthorizedAccessException();
                    continue;
                }
                if (!binary || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not { IsAbsoluteUri:true } next || next.Scheme != "https" ||
                    !next.IsDefaultPort || next.UserInfo != "" ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new HttpRequestException();
                url = next;
            }
        }
        throw new HttpRequestException();
    }
    public async Task<Upgrade?> Latest(string installed, CancellationToken token)
    {
        using var response = await Request("latest", false, token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(MaxMeta, token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        return ParseRelease(doc.RootElement, installed);
    }
    async Task Fetch(ReleaseFile asset, Stream output, IProgress<int>? progress, CancellationToken token)
    {
        using var response = await Request("assets/" + asset.Id, true, token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long size && size != asset.Size) throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = new byte[81920];
        long total = 0;
        int last = -1;
        while (true)
        {
            int n = await input.ReadAsync(bytes, token).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
            if (total > asset.Size) throw new InvalidDataException();
            hash.AppendData(bytes, 0, n);
            await output.WriteAsync(bytes.AsMemory(0, n), token).ConfigureAwait(false);
            int percent = (int)(100 * total / asset.Size);
            if (percent != last) { progress?.Report(percent); last = percent; }
        }
        if (total != asset.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(asset.Sha256)))
            throw new InvalidDataException();
    }
    public async Task Download(Upgrade release, string file, IProgress<int> progress, CancellationToken token)
    {
        using var meta = new MemoryStream();
        await Fetch(release.Metadata, meta, null, token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(meta.ToArray());
        var info = json.RootElement;
        if (info.GetProperty("version").GetString() != release.Version ||
            info.GetProperty("package").GetString() != release.Bundle.Name ||
            info.GetProperty("size").GetInt64() != release.Bundle.Size ||
            info.GetProperty("sha256").GetString() != release.Bundle.Sha256) throw new InvalidDataException();
        string partial = file + ".part";
        await using var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await Fetch(release.Bundle, output, progress, token).ConfigureAwait(false);
            await output.DisposeAsync();
            token.ThrowIfCancellationRequested();
            File.Move(partial, file);
        }
        catch { await output.DisposeAsync(); File.Delete(partial); throw; }
    }
}
