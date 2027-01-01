using Microsoft.Win32;
namespace ConText;

public partial class MainWindow
{
    static readonly string[] extensions = ["context", "atext", "json", "csv", "tsv", "txt", "xml"];
    static readonly string[] exportLabels = extensions.Select((v,i)=>i==1?"Архив библиотеки":v).ToArray();
    const string filter = "ConText|*.context|Архив библиотеки|*.atext|JSON|*.json|CSV|*.csv|TSV|*.tsv|TXT|*.txt|XML|*.xml";
    async void ImportPath(string? path = null, bool atext = false)
    {
        if (!Leave()) return;
        if (path == null)
        {
            var picker = new OpenFileDialog { Filter = "Все форматы ConText|*.atext;*.context;*.json;*.csv;*.tsv;*.txt;*.xml|" + filter, FilterIndex = atext ? 3 : 1 };
            if (picker.ShowDialog(this) != true) return;
            path = picker.FileName;
        }
        try
        {
            var incoming = await Task.Run(() => Exchange.Read(path));
            if (!Leave()) return;
            int folders = incoming.Items.Count(i => i.Folder);
            int groups = incoming.Items.Count(i => i.Folder && i.Keys.Length != 0);
            int aliases = incoming.Items.Count(i => !i.Folder && i.Keys.Length != 0);
            int noKey = incoming.Items.Count(i => !i.Folder && i.Keys.Length == 0);
            int empty = incoming.Items.Count(i => !i.Folder && string.IsNullOrWhiteSpace(i.Text));
            var seen = Lib.Items.SelectMany(e => e.Keys).ToHashSet(StringComparer.Ordinal);
            int dup = incoming.Items.Count(i => catalog.ById.ContainsKey(i.Id));
            int repeated = incoming.Items.Sum(i => i.Keys.Count(k => !seen.Add(k)));
            var keys = seen.Order(StringComparer.Ordinal).ToArray();
            int prefixes = keys.Zip(keys.Skip(1)).Count(pair => pair.Second.StartsWith(pair.First, StringComparison.Ordinal));
            int fields = incoming.Items.Sum(e=>e.Fields.Length);
            int review = incoming.Items.Count(e=>e.ReviewFields);
            var msg = $"Разделов  {folders}  ·  С сокращением  {groups}\nШаблонов  {incoming.Items.Count - folders}  ·  С сокращениями  {aliases}\nБез сокращения  {noKey}  ·  Без текста  {empty}\nЗаполняемых полей  {fields}\n\nСовпадений с библиотекой по ID  {dup}\nСовпадающих сокращений  {repeated}\nОбщих префиксов  {prefixes}\n";
            if (incoming.ReassignedIds > 0) msg+=$"Повторных ID в файле  {incoming.ReassignedIds}. Назначены новые номера. Все записи сохранены.\n";
            if (review > 0) msg+=$"Шаблонов для проверки  {review}. Для внешних ссылок без доступного значения потребуется ручной ввод.\n";
            msg+="\nПеред импортом ConText сохранит текущую библиотеку.";
            int clipboardCount=incoming.Items.Count(e=>e.Fields.Any(f=>f.Kind==FieldKind.Clipboard));
            if (clipboardCount!=0) msg+=$"\n\nШаблонов с чтением буфера обмена при подстановке — {clipboardCount}. Проверьте источник перед импортом.";
            bool conflict = dup + repeated > 0;
            int choice = conflict ? Decide(this, "Импорт библиотеки", msg + "\nЕсли сокращение совпадает, при вводе появится список активных вариантов. При замене сокращения перейдут к новым записям.",
                "Загрузить все", "Пропустить совпадения", "Заменить", "Вручную", "Отмена") : Decide(this, "Импорт библиотеки", msg, "Загрузить все", "Отмена");
            if (choice < 0 || choice > 3 || !conflict && choice != 0) return;
            var merged = Lib.Items.Count == 0 && choice == 0 ? incoming : Lib.Merge(incoming, e =>
            {
                int c = choice == 3 ? Decide(this, "Совпадение", e.Title + " · " + e.Badge, "Оставить оба", "Пропустить", "Заменить", "Отмена") : choice;
                return c switch { 0 => Resolution.KeepAll, 1 => Resolution.Skip, 2 => Resolution.Replace, _ => Resolution.Cancel };
            });
            if (Commit(merged, null, true)) { if (p.View!=views[0] || Search.Text.Length!=0) Switch(views[0]); Notify("Импорт завершён"); }
        }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) { NoticeDialog(this, "Не удалось импортировать файл.\n" + ex.Message, "ConText"); }
    }
    void ExportData(Library data)
    {
        var save = new SaveFileDialog { FileName = "ConText", Filter = filter, FilterIndex = Math.Max(1, Array.IndexOf(extensions, p.Format) + 1), AddExtension = true };
        if (save.ShowDialog(this) != true) return;
        if (save.FilterIndex is 2 or 4 or 5 or 6 && Decide(this, "Совместимость формата",
            save.FilterIndex == 2 ? "В архиве сохраняются сокращения и структура. Специальные настройки ConText и горячие клавиши сохраняются в .context." : "Будут сохранены текст и основные поля без форматирования. Для полной копии выберите .context.", "Экспортировать", "Отмена") != 0) return;
        Guard(() => { Exchange.Write(save.FileName, data); Notify("Экспорт завершён"); });
    }
}
