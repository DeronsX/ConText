using ConText.Core;

namespace ConText;

// This opt-in mode can only use a fresh, disposable database and one external test window.
internal static class Lab
{
    static nint window;
    static uint process;
    internal static bool Active => window != 0;
    internal static bool Allows(nint hwnd, uint pid) => !Active || (window == hwnd && process == pid);
    internal static bool NoHook { get; private set; }
    internal static bool PassThrough { get; private set; }
    internal static string Stage { get; private set; } = "full";
    internal static string? Root { get; private set; }
    internal const uint Synthetic = 0x4C414231;
    internal static void Init(string[] args)
    {
        NoHook = args.Contains("--no-hook");
        PassThrough = args.Contains("--pass-through");
        string? value = args.SingleOrDefault(x => x.StartsWith("--lab=", StringComparison.Ordinal));
        if (value == null) return;
        var parts = value[6..].Split(',');
        if (parts.Length != 3 || !nint.TryParse(parts[0], out window) || window == 0 ||
            !uint.TryParse(parts[1], out process) || process == 0 ||
            Native.GetWindowThreadProcessId(window, out var actual) == 0 || process != actual ||
            parts[2] is not ("idle" or "off" or "pass" or "decode" or "translate" or "match" or "full"))
            throw new ArgumentException("Недоступно окно теста.");
        Stage = parts[2];
        NoHook |= Stage == "off";
        PassThrough |= Stage == "pass";
        Root = Path.Combine(AppContext.BaseDirectory, "diagnostics", "run-" + Guid.NewGuid().ToString("N"));
    }
    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    internal static bool Alive => Active && Native.GetWindowThreadProcessId(window, out var actual) != 0 && process == actual;
    internal static void Signal(nint owner, int status)
    {
        if (Alive && !PostMessageW(window, 0x8000 + 50, owner, status)) TraceLog.Write("lab", "signal-failed");
    }
    internal static Library Samples()
    {
        var group = new Entry { Folder = true, Name = "Lab", Keys = ["zzg"], AnyLayout = true };
        var root = new Entry { Folder=true, Name="Раздел", Keys=["zzn"], AnyLayout=true };
        var sub = new Entry { Folder=true, Name="Подраздел", Parent=root.Id };
        var input = new FieldSpec { Name="Поле", Required=true, Default="Тест" };
        var lib = new Library().Put(group,root,sub,
            new Entry { Parent=sub.Id, Text="Nested" },
            new Entry { Parent=sub.Id, Name="Ввод", Order=1, Text=input.Token+" "+input.Token, Fields=[input] },
            new Entry { Keys=["zzf"], AnyLayout=true, Text=input.Token+" "+input.Token, Fields=[input] },
            new Entry { Parent = group.Id, Name = "Подтверждение заявки", Text = "One" },
            new Entry { Parent = group.Id, Name = "Время доставки", Text = "Two", Order = 1 },
            new Entry { Name = "Быстрый ответ", Keys = ["zzx"], Text = "OK", AnyLayout = true },
            new Entry { Keys = ["zzc"], Text = "Только{{clip}} шаблон", AnyLayout = true },
            new Entry { Keys = ["zzb"], Text = "{{clip}}", AnyLayout = true },
            new Entry { Keys = ["zzm"], Text = "Привет 👋\r\nHello", AnyLayout = true },
            new Entry { Keys = ["zzr"], Text = "Тест", Html = "<b>Тест</b>", Mode = ContentMode.Rich, AnyLayout = true },
            new Entry { Name = "Длинный текст", Keys = ["zzl"], Text = new string('A', 10000), AnyLayout = true });
        // Exercise the real aText codec and merge, including a menu that shares its prefix.
        // The second alias uses the same physical keys in an EN test session.
        var promo = new Entry { Folder = true, Name = "Акции", Keys = ["промо"] };
        var fixture = new Library().Put(promo,
            new Entry { Parent = promo.Id, Keys = ["промо1", "ghjvj1"], Text = "Promo" },
            new Entry { Parent = promo.Id, Keys = ["промо2", "ghjvj2"], Text = "Short" },
            new Entry { Parent = promo.Id, Keys = ["промо20", "ghjvj20"], Text = "Long" },
            new Entry { Keys = ["VPN", "ВПН", "vps"], Text = "Tunnel" },
            new Entry { Keys = ["zzi"], Name="Запрос 21", Text="ID <atext flags='4' type='field'>✎</atext> / <atext type='field' fieldtype2='2' item0='55' item1='70'>✎≡Сумма</atext>" },
            new Entry { Keys = ["zzd"], Name="Заявка 1", Text="One" },
            new Entry { Keys = ["zzd"], Name="Заявка 2", Text="Two <atext flags='4' type='field'>✎</atext>" },
            new Entry { Keys = ["zzp"], Text = "Prefix" },
            new Entry { Keys = ["zzp1"], Text = "Extended" });
        var imported = AText.Import(AText.Export(fixture));
        lib = lib.Merge(imported.Put(imported.Get(promo.Id)! with { AnyLayout = true }), _ => Resolution.KeepAll);
        string[] names = ["Адрес офиса", "Ответ на вопрос", "Письмо клиенту", "Благодарность", "Контактные данные", "Статус заказа", "Договор", "Завершение диалога"];
        for (int i = 0; i < names.Length; i++)
            lib.Items.Add(new Entry { Parent = group.Id, Name = names[i], Text = "Test", Order = i + 2 });
        for (int i = lib.Items.Count; i < 10000; i++) lib.Items.Add(new Entry { Keys = [$"!{i:D5}"], Text = "Test" });
        return lib;
    }
}
