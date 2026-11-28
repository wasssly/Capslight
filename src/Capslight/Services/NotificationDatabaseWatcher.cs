using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// База wpndatabase.db получает каждое уведомление независимо от баннера и режима «Не беспокоить».
/// Система держит её открытой, поэтому читается копия вместе с -wal через winsqlite3.dll.
/// </summary>
internal sealed class NotificationDatabaseWatcher : IDisposable
{
    private const int SqliteOk = 0, SqliteRow = 100, SqliteOpenReadWrite = 2;

    private readonly Action<Toast> _post;
    private readonly AppSettings _settings;
    private readonly Func<bool> _allowed;
    private readonly string _folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Notifications");

    private System.Threading.Timer? _timer;
    private bool _busy;
    private long _lastId = -1;
    private DateTime _lastWrite = DateTime.MinValue;
    private int _failures;
    private bool _schemaLogged;

    public NotificationDatabaseWatcher(Action<Toast> post, AppSettings settings, Func<bool> allowed)
    {
        _post = post;
        _settings = settings;
        _allowed = allowed;
    }

    public void Start() => _timer = new System.Threading.Timer(_ => Tick(), null, 2000, 1000);

    private void Tick()
    {
        if (_busy || _failures >= 5)
            return;

        _busy = true;
        try
        {
            if (!_allowed() || !(_settings.NotifyWindows || _settings.NotifyTelegram || _settings.NotifyDiscord))
                return;

            var db = Path.Combine(_folder, "wpndatabase.db");
            var wal = db + "-wal";
            if (!File.Exists(db))
            {
                Fail("файл базы уведомлений не найден: " + db);
                return;
            }

            var stamp = new[] { File.GetLastWriteTimeUtc(db), File.Exists(wal) ? File.GetLastWriteTimeUtc(wal) : DateTime.MinValue }.Max();
            if (stamp == _lastWrite && _lastId >= 0)
                return; // с прошлого раза в базу ничего не писали

            _lastWrite = stamp;
            ReadNew(db);
            _failures = 0;
        }
        catch (Exception ex)
        {
            _failures++;
            Log.Write(ex, "NotificationDatabaseWatcher.Tick (попытка " + _failures + ")");
            if (_failures >= 5)
                Log.Write("База уведомлений: слишком много ошибок подряд, чтение базы остановлено до перезапуска");
        }
        finally
        {
            _busy = false;
        }
    }

    private void Fail(string reason)
    {
        _failures++;
        Log.Write("База уведомлений: " + reason);
    }

    private void ReadNew(string db)
    {
        var temp = Path.Combine(Path.GetTempPath(), "Capslight-wpn-" + Environment.ProcessId);
        Directory.CreateDirectory(temp);
        var copy = Path.Combine(temp, "wpndatabase.db");

        CopyShared(db, copy);
        if (File.Exists(db + "-wal"))
            CopyShared(db + "-wal", copy + "-wal");
        else
            File.Delete(copy + "-wal");

        if (Sqlite3OpenV2(copy, out var handle, SqliteOpenReadWrite, null) != SqliteOk)
        {
            Fail("не удалось открыть копию базы");
            Sqlite3Close(handle);
            return;
        }

        try
        {
            if (!_schemaLogged)
            {
                _schemaLogged = true;
                Log.Write("База уведомлений: таблицы: " + string.Join(", ", Query(handle, "SELECT name FROM sqlite_master WHERE type='table'", 1)
                    .Select(r => r[0])));

                foreach (var table in new[] { "Notification", "NotificationHandler" })
                {
                    Log.Write($"База уведомлений: колонки {table}: " + string.Join(", ",
                        Query(handle, $"PRAGMA table_info({table})", 2).Select(r => r[1])));
                }
            }

            var rows = Query(handle,
                "SELECT n.Id, h.PrimaryId, n.Payload, n.ArrivalTime FROM Notification n " +
                "LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId " +
                "WHERE n.Type = 'toast' ORDER BY n.Id", 4, blobColumn: 2);

            if (rows.Count == 0)
            {
                if (_lastId < 0)
                    _lastId = 0;

                return;
            }

            var newest = rows.Max(r => long.Parse(r[0]!));
            if (_lastId < 0)
            {
                _lastId = newest; // то, что лежало до запуска, не показываем
                Log.Write($"База уведомлений: читаем, последний номер {newest}");
                return;
            }

            foreach (var row in rows)
            {
                var id = long.Parse(row[0]!);
                if (id <= _lastId)
                    continue;

                _lastId = id;
                Handle(row[1] ?? string.Empty, row[2] ?? string.Empty);
            }
        }
        finally
        {
            Sqlite3Close(handle);
        }
    }

    private void Handle(string handler, string xml)
    {
        try
        {
            var document = XDocument.Parse(xml.TrimStart('\uFEFF'));
            var toast = document.Root;
            var scenario = toast?.Attribute("scenario")?.Value ?? string.Empty;
            var launch = toast?.Attribute("launch")?.Value;

            var binding = document.Descendants("binding")
                .FirstOrDefault(b => string.Equals((string?)b.Attribute("template"), "ToastGeneric", StringComparison.OrdinalIgnoreCase))
                ?? document.Descendants("binding").FirstOrDefault();

            var texts = binding?.Elements("text").Select(t => t.Value.Trim()).Where(t => t.Length > 0).ToList() ?? new List<string>();
            Log.Write($"Уведомление Windows (база): приложение \"{handler}\", сценарий \"{scenario}\", параметры запуска: {MessengerToasts.LaunchKeys(launch)}, {MessengerToasts.Describe(texts)}");

            if (texts.Count == 0)
                return;

            var kind = MessengerToasts.Detect(handler, texts, launch);
            if (!MessengerToasts.Wanted(kind, _settings))
                return;

            var toastCard = MessengerToasts.Create(handler, texts, null, _settings,
                isCall: scenario.Equals("incomingCall", StringComparison.OrdinalIgnoreCase), launch: launch, scenario: scenario.ToLowerInvariant());

            if (toastCard != null && !MessengerToasts.IsDuplicate(toastCard))
                _post(toastCard);
        }
        catch (Exception ex)
        {
            Log.Write(ex, "NotificationDatabaseWatcher.Handle");
        }
    }

    private static void CopyShared(string from, string to)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static List<string?[]> Query(IntPtr handle, string sql, int columns, int blobColumn = -1)
    {
        var rows = new List<string?[]>();
        if (Sqlite3Prepare(handle, sql, -1, out var statement, IntPtr.Zero) != SqliteOk)
            throw new InvalidOperationException("sqlite: не удалось подготовить запрос: " + Marshal.PtrToStringUTF8(Sqlite3Errmsg(handle)));

        try
        {
            while (Sqlite3Step(statement) == SqliteRow)
            {
                var row = new string?[columns];
                for (var i = 0; i < columns; i++)
                {
                    if (i == blobColumn)
                    {
                        var length = Sqlite3ColumnBytes(statement, i);
                        var pointer = Sqlite3ColumnBlob(statement, i);
                        if (pointer == IntPtr.Zero || length <= 0)
                            continue;

                        var bytes = new byte[length];
                        Marshal.Copy(pointer, bytes, 0, length);
                        row[i] = Decode(bytes);
                    }
                    else
                    {
                        row[i] = Marshal.PtrToStringUTF8(Sqlite3ColumnText(statement, i));
                    }
                }

                rows.Add(row);
            }
        }
        finally
        {
            Sqlite3Finalize(statement);
        }

        return rows;
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes.Length > 3 && bytes[1] == 0 && bytes[3] == 0)))
            return Encoding.Unicode.GetString(bytes);

        return Encoding.UTF8.GetString(bytes);
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _timer = null;

        try
        {
            Directory.Delete(Path.Combine(Path.GetTempPath(), "Capslight-wpn-" + Environment.ProcessId), true);
        }
        catch
        {
            // временная копия не обязательна
        }
    }

    // winsqlite3.dll входит в Windows 10 и 11
    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CharSet = CharSet.Ansi)]
    private static extern int Sqlite3OpenV2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr handle, int flags, string? vfs);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close")]
    private static extern int Sqlite3Close(IntPtr handle);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2")]
    private static extern int Sqlite3Prepare(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr statement, IntPtr tail);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step")]
    private static extern int Sqlite3Step(IntPtr statement);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize")]
    private static extern int Sqlite3Finalize(IntPtr statement);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text")]
    private static extern IntPtr Sqlite3ColumnText(IntPtr statement, int column);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_blob")]
    private static extern IntPtr Sqlite3ColumnBlob(IntPtr statement, int column);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_bytes")]
    private static extern int Sqlite3ColumnBytes(IntPtr statement, int column);

    [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_errmsg")]
    private static extern IntPtr Sqlite3Errmsg(IntPtr handle);
}
