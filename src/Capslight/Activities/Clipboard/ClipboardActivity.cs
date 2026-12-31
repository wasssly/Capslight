using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Capslight.Core;
using Capslight.Services;

namespace Capslight.Activities.Clipboard;

/// <summary>Строка списка в раскрытом виде: запись, одна строка превью, миниатюра и возраст («5 мин»).</summary>
public sealed class ClipboardRow
{
    // Удалённые записи не должны оставаться в памяти из-за кэша. В группе поиск может выбрать другой файл.
    private static readonly ConditionalWeakTable<ClipboardEntry, Dictionary<string, ImageSource?>> Thumbnails = new();

    internal static ClipboardRow? Create(ClipboardEntry entry, string query)
    {
        string preview;
        string? path = null;
        switch (entry.Kind)
        {
            case ClipboardKind.Image:
                preview = ImageLabel(entry.Png);
                break;
            case ClipboardKind.Files:
                var paths = entry.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                path = paths.FirstOrDefault(p => FileName(p).Contains(query, StringComparison.OrdinalIgnoreCase));
                if (path == null)
                    return null;
                preview = FileName(path);
                if (paths.Length > 1)
                    preview += $"  +{paths.Length - 1}";
                break;
            default:
                preview = string.Join(' ', entry.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                break;
        }

        if (query.Length > 0 && !preview.Contains(query, StringComparison.OrdinalIgnoreCase))
            return null;

        return new ClipboardRow(entry, preview, query, path);

        static string FileName(string path) => Path.GetFileName(path.TrimEnd('\\', '/'));
    }

    private ClipboardRow(ClipboardEntry entry, string preview, string query, string? path)
    {
        Entry = entry;
        Query = query;
        SearchText = preview;
        Preview = preview.Length > 160 ? preview[..160] : preview;
        if (path != null || entry.Png != null)
        {
            var images = Thumbnails.GetOrCreateValue(entry);
            var key = path ?? string.Empty;
            if (!images.TryGetValue(key, out var image))
            {
                image = path != null ? ShellIcon.Get(path) : Decode(entry.Png, 72);
                images[key] = image;
            }
            Thumb = image;
        }

        var age = DateTime.UtcNow - entry.Utc;
        Age = age.TotalMinutes < 1 ? Loc.T("clip.now")
            : age.TotalHours < 1 ? Loc.T("clip.min", (int)age.TotalMinutes)
            : age.TotalDays < 1 ? Loc.T("clip.hour", (int)age.TotalHours)
            : Loc.T("clip.day", (int)age.TotalDays);
    }

    public ClipboardEntry Entry { get; }
    public string Preview { get; }
    internal string Query { get; }
    internal string SearchText { get; }
    public string Age { get; }
    public string RemoveLabel => Loc.T("history.remove");
    public ImageSource? Thumb { get; }
    public bool HasThumb => Thumb != null;

    private static string ImageLabel(byte[]? png)
    {
        if (png is { Length: > 24 })
        {
            var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            var height = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            if (width > 0 && height > 0)
                return $"{Loc.T("clip.image")} {width}×{height}";
        }

        return Loc.T("clip.image");
    }

    internal static BitmapImage? Decode(byte[]? png, int? decodeWidth = null)
    {
        if (png == null)
            return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (decodeWidth is int width)
                image.DecodePixelWidth = width;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Слушает системное событие буфера (без опроса). Клик по записи копирует её обратно, файлы остаются файлами.
/// Содержимое, которое менеджеры паролей помечают как исключаемое из истории, не сохраняется.
/// </summary>
public sealed class ClipboardActivity : IslandActivity
{
    private const int VisibleCount = 6;
    private const int PageSize = VisibleCount * 2;
    private int _limit = PageSize;
    private int _loaded;
    private const int WmClipboardUpdate = 0x031D;
    private const string ExcludeFormat = "ExcludeClipboardContentFromMonitorProcessing";

    private readonly AppSettings _settings;
    private readonly Action<Toast>? _postToast;
    private readonly ClipboardHistory _history = new();
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _maintenance = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly DispatcherTimer _openGuard = new() { Interval = TimeSpan.FromSeconds(1.5) };

    private HwndSource? _source;
    private DateTime _ignoreUntil = DateTime.MinValue;
    private bool _open;
    private bool _pointerSeen;
    private bool _seenExpanded;

    public ClipboardActivity(AppSettings settings, Action<Toast>? postToast)
    {
        _settings = settings;
        _postToast = postToast;

        CompactView = new ClipboardCompactView { DataContext = this };

        _history.Changed += OnHistoryChanged;
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await CaptureAsync(++_captureId);
        };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _history.Save(Retention);
        };
        _maintenance.Tick += (_, _) => _history.Purge(Retention);
        _openGuard.Tick += (_, _) =>
        {
            _openGuard.Stop();
            if (_open && !_seenExpanded)
                Close(); // остров занят чем-то важным и не показал список: не держим его «открытым» втайне
        };

        Loc.Changed += OnLanguageChanged;
        Current = this;
    }

    /// <summary>Нужен настройкам, чтобы очистить историю кнопкой.</summary>
    public static ClipboardActivity? Current { get; private set; }

    public override string Id => "clipboard";
    public override int Priority => 20;
    public override bool PrefersExpanded => _open;

    // Пока курсор не побывал на списке, остров держится открытым (список мог открыться без мыши).
    // Как только курсор был и ушёл, остров сворачивается сам, как с любым другим видом.
    public override bool KeepsIslandOpen => _open && !_pointerSeen;

    /// <summary>Курсор оказался над списком: дальше он сворачивается, когда курсор уходит.</summary>
    public void NotePointer() => _pointerSeen = true;

    public override Size CompactSize => new(118, 34);

    public override Size ExpandedSize
    {
        get
        {
            var rows = Math.Max(1, Math.Min(VisibleCount, Rows.Count));
            return new Size(400, 52 + rows * (IsEmpty ? 56 : 38) + 16);
        }
    }

    public override FrameworkElement CompactView { get; }
    private ClipboardView? _expandedView;
    public override bool CanExpand => true;

    public override ClipboardView ExpandedView => _expandedView ??= new ClipboardView { DataContext = this };

    public override IEnumerable<MenuRow> MenuRows => new[]
    {
        new MenuRow(
            Loc.T("clip.title"),
            () => _history.Items.Count > 0 ? _history.Items.Count.ToString() : null,
            Open)
    };

    private string _query = string.Empty;
    public ObservableCollection<ClipboardRow> Rows { get; } = new();
    public bool IsEmpty => Rows.Count == 0;
    public bool HasRows => Rows.Count > 0;
    public int Count => _history.Items.Count;
    public bool CanClear => HasRows && _query.Length == 0;
    public string Title => _query.Length == 0 ? Loc.T("clip.title") : Loc.T("history.matches", Rows.Count);
    public string ClearLabel => Loc.T("clip.clear");
    public string EmptyHint => Loc.T(_query.Length == 0 ? "clip.empty" : "settings.searchNone");

    internal void Search(string query)
    {
        var next = query.Trim();
        if (_query == next)
            return;
        _query = next;
        _limit = PageSize;
        RefreshRows();
    }

    private string Retention => _settings.ClipboardRetention;

    public void Open()
    {
        _limit = PageSize;
        _history.Purge(Retention);
        RefreshRows();

        _seenExpanded = false;
        _pointerSeen = false;
        _open = true;
        _openGuard.Stop();
        _openGuard.Start();
        IsActive = true;
    }

    public void Close()
    {
        _openGuard.Stop();

        if (!_open)
            return;

        _open = false;
        _expandedView?.ResetSearch();
        IsActive = false;
    }

    private int _copyId;

    public async void Copy(ClipboardRow row)
    {
        var entry = row.Entry;
        var id = ++_copyId;
        var failure = await TrySetClipboardAsync(entry, id);
        if (id != _copyId)
            return;

        if (failure != null)
        {
            Close();
            _postToast?.Invoke(new Toast(ToastKind.Warning, "Info", Loc.T(failure), Remember: false));
            return;
        }

        // Наше собственное копирование не должно заново попасть в историю как новая запись.
        _ignoreUntil = DateTime.UtcNow.AddMilliseconds(900);
        _history.MoveToTop(entry);

        Close();
        _postToast?.Invoke(new Toast(ToastKind.Good, "Check", Loc.T("clip.copied"), row.Preview, Remember: false));
    }

    private async Task<string?> TrySetClipboardAsync(ClipboardEntry entry, int id)
    {
        try
        {
            switch (entry.Kind)
            {
                case ClipboardKind.Files:
                    var existing = entry.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Where(p => File.Exists(p) || Directory.Exists(p)).ToArray();
                    if (existing.Length == 0)
                        return "clip.filesGone";

                    var list = new StringCollection();
                    list.AddRange(existing);
                    await RetryAsync(id, () => System.Windows.Clipboard.SetFileDropList(list));
                    return null;

                case ClipboardKind.Image:
                    var image = ClipboardRow.Decode(entry.Png);
                    if (image == null)
                        return "clip.failed";

                    await RetryAsync(id, () => System.Windows.Clipboard.SetImage(image));
                    return null;

                default:
                    await RetryAsync(id, () => System.Windows.Clipboard.SetDataObject(entry.Text, true));
                    return null;
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardActivity.Copy");
            return "clip.failed";
        }
    }

    // Буфер может быть занят другой программой.
    private async Task RetryAsync(int id, Action action)
    {
        for (var attempt = 0; id == _copyId; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (ExternalException) when (attempt < 4)
            {
                await Task.Delay(40);
            }
        }
    }

    internal Action? Remove(ClipboardRow row) => _history.Remove(row.Entry, Retention);

    private bool _clearing;

    public void Clear()
    {
        _expandedView?.DismissUndo();
        _history.Clear();
    }

    internal Action BeginClear()
    {
        // Историю очищаем сразу, а старые строки оставляем на экране до конца анимации.
        var removed = _history.Items.ToArray();
        _clearing = true;
        _history.Clear();
        return () => _history.RestoreCleared(removed, Retention);
    }

    internal void FinishClear()
    {
        _clearing = false;
        _limit = PageSize;
        RefreshRows();
    }

    /// <summary>Срок хранения или переключатель в настройках изменились.</summary>
    public void ApplySettings()
    {
        _history.Purge(Retention);
        _history.Save(Retention); // для «До выхода» это удаляет файл с диска
    }

    public override Task StartAsync()
    {
        _history.Load(Retention);
        RefreshRows();

        try
        {
            var parameters = new HwndSourceParameters("CapslightClipboard")
            {
                ParentWindow = new IntPtr(-3), // HWND_MESSAGE: окно только для сообщений, на экране его нет
                WindowStyle = 0
            };
            _source = new HwndSource(parameters);
            _source.AddHook(WndProc);

            if (!AddClipboardFormatListener(_source.Handle))
                Log.Write(new InvalidOperationException("AddClipboardFormatListener failed"), "ClipboardActivity.Start");
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardActivity.Start");
        }

        _maintenance.Start();
        return Task.CompletedTask;
    }

    public override void Stop()
    {
        base.Stop();

        _debounce.Stop();
        _captureId++;
        _copyId++;
        _saveTimer.Stop();
        _maintenance.Stop();
        _openGuard.Stop();
        Loc.Changed -= OnLanguageChanged;

        _history.Save(Retention);

        if (_source != null)
        {
            RemoveClipboardFormatListener(_source.Handle);
            _source.RemoveHook(WndProc);
            _source.Dispose();
            _source = null;
        }

        if (ReferenceEquals(Current, this))
            Current = null;
    }

    protected override void OnPresentationChanged()
    {
        if (!_open)
            return;

        if (Presentation == Presentation.Expanded)
        {
            _seenExpanded = true;
            return;
        }

        // Список показывали, а теперь остров свернули или его занял другой модуль: закрываем.
        if (_seenExpanded)
            Application.Current.Dispatcher.BeginInvoke(new Action(Close));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate)
        {
            _captureId++;
            _debounce.Stop();
            _debounce.Start();
        }

        return IntPtr.Zero;
    }

    private int _captureId;

    private async Task CaptureAsync(int id)
    {
        if (DateTime.UtcNow < _ignoreUntil)
            return;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (System.Windows.Clipboard.ContainsData(ExcludeFormat))
                    return; // менеджер паролей просит не сохранять

                // Файлы важнее текста (проводник кладёт и пути, и имена), текст важнее картинки (Excel кладёт оба).
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var files = System.Windows.Clipboard.GetFileDropList().Cast<string>().ToList();
                    _history.AddFiles(files, Retention);
                }
                else if (System.Windows.Clipboard.ContainsText())
                {
                    _history.AddText(System.Windows.Clipboard.GetText(), Retention);
                }
                else if (System.Windows.Clipboard.ContainsImage())
                {
                    var png = EncodePng(System.Windows.Clipboard.GetImage());
                    if (png != null)
                        _history.AddImage(png, Retention);
                }

                return;
            }
            catch (ExternalException)
            {
                await Task.Delay(30);
                if (id != _captureId || DateTime.UtcNow < _ignoreUntil)
                    return;
            }
        }
    }

    private static byte[]? EncodePng(BitmapSource? bitmap)
    {
        if (bitmap == null || (long)bitmap.PixelWidth * bitmap.PixelHeight > 40_000_000)
            return null;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "ClipboardActivity.EncodePng");
            return null;
        }
    }

    private void OnHistoryChanged()
    {
        RefreshRows();

        _saveTimer.Stop();
        _saveTimer.Start();
    }

    internal bool LoadMore()
    {
        if (_clearing || _loaded >= Count)
            return false;

        _limit += PageSize;
        AppendRows();
        return true;
    }

    private void AppendRows()
    {
        var end = _query.Length == 0 ? Math.Min(_limit, Count) : Count;
        while (_loaded < end)
        {
            if (ClipboardRow.Create(_history.Items[_loaded++], _query) is { } row)
                Rows.Add(row);
        }
    }

    private void RefreshRows()
    {
        if (_clearing)
            return;

        Rows.Clear();
        _loaded = 0;
        AppendRows();

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Count));
        InvalidateLayout();
    }

    private void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(ClearLabel));
        _expandedView?.UpdateSearchLanguage();
        RefreshRows();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
