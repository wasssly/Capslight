using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Capslight.Core;

namespace Capslight.Services;

/// <summary>
/// Находит файлы, которые процесс держит открытыми (как это делает «Диспетчер ресурсов» Windows).
/// Локальный плеер во время игры держит аудиофайл открытым, так что по процессу можно узнать, какой именно трек звучит.
/// Работает только для процессов того же пользователя и не требует прав администратора.
/// </summary>
internal static class OpenFileFinder
{
    private const int SystemExtendedHandleInformation = 64;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint ProcessDupHandle = 0x0040;
    private const uint DuplicateSameAccess = 0x2;
    private const uint FileTypeDisk = 1;

    // SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX на 64-разрядной Windows: 40 байт.
    private const int EntrySize = 40;
    private const int HeaderSize = 16;

    // С этими правами обычно открыты каналы с ожидающим вводом: запрос имени такого дескриптора может зависнуть.
    private static readonly HashSet<uint> HangProneAccess = new() { 0x0012019F, 0x001A019F, 0x00120189, 0x00100000 };

    /// <summary>Пути открытых дисковых файлов процесса с нужными расширениями. Пусто, если не удалось.</summary>
    public static IReadOnlyList<string> FindOpenFiles(int processId, ISet<string> extensions)
    {
        var result = new List<string>();
        if (!Environment.Is64BitProcess)
            return result;

        IntPtr buffer = IntPtr.Zero;
        IntPtr process = IntPtr.Zero;

        try
        {
            // Свой файл открываем сами, чтобы узнать, какой номер типа у файловых дескрипторов в этой версии Windows.
            var probePath = Path.GetTempFileName();
            using var probe = new FileStream(probePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose);
            var probeHandle = probe.SafeFileHandle.DangerousGetHandle().ToInt64();
            var ownPid = Environment.ProcessId;

            buffer = ReadHandleTable(out var count);
            if (buffer == IntPtr.Zero)
                return result;

            var fileTypeIndex = -1;
            for (long i = 0; i < count; i++)
            {
                var entry = IntPtr.Add(buffer, (int)(HeaderSize + i * EntrySize));
                if (Marshal.ReadInt64(entry, 8) == ownPid && Marshal.ReadInt64(entry, 16) == probeHandle)
                {
                    fileTypeIndex = Marshal.ReadInt16(entry, 30);
                    break;
                }
            }

            if (fileTypeIndex < 0)
                return result;

            process = OpenProcess(ProcessDupHandle, false, processId);
            if (process == IntPtr.Zero)
                return result; // процесс запущен от другого пользователя или с повышенными правами

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (long i = 0; i < count; i++)
            {
                var entry = IntPtr.Add(buffer, (int)(HeaderSize + i * EntrySize));
                if (Marshal.ReadInt64(entry, 8) != processId
                    || Marshal.ReadInt16(entry, 30) != fileTypeIndex
                    || HangProneAccess.Contains((uint)Marshal.ReadInt32(entry, 24)))
                {
                    continue;
                }

                var path = PathOf(process, new IntPtr(Marshal.ReadInt64(entry, 16)));
                if (path != null
                    && extensions.Contains(Path.GetExtension(path))
                    && File.Exists(path)
                    && seen.Add(path))
                {
                    result.Add(path);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write(ex, "OpenFileFinder.FindOpenFiles");
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);

            if (process != IntPtr.Zero)
                CloseHandle(process);
        }

        return result;
    }

    private static IntPtr ReadHandleTable(out long count)
    {
        count = 0;
        var size = 4 * 1024 * 1024;

        while (size <= 256 * 1024 * 1024)
        {
            var buffer = Marshal.AllocHGlobal(size);
            var status = NtQuerySystemInformation(SystemExtendedHandleInformation, buffer, size, out var needed);

            if (status == 0)
            {
                count = Marshal.ReadIntPtr(buffer).ToInt64();
                return buffer;
            }

            Marshal.FreeHGlobal(buffer);

            if (status != StatusInfoLengthMismatch)
                return IntPtr.Zero;

            size = Math.Max(size * 2, needed + 1024 * 1024);
        }

        return IntPtr.Zero;
    }

    // Дескриптор чужого процесса приходится копировать к себе, иначе Windows не скажет путь файла.
    private static string? PathOf(IntPtr process, IntPtr handle)
    {
        if (!DuplicateHandle(process, handle, GetCurrentProcess(), out var copy, 0, false, DuplicateSameAccess))
            return null;

        try
        {
            if (GetFileType(copy) != FileTypeDisk)
                return null;

            var builder = new StringBuilder(1024);
            var length = GetFinalPathNameByHandleW(copy, builder, (uint)builder.Capacity, 0);
            if (length == 0 || length >= builder.Capacity)
                return null;

            var path = builder.ToString();
            return path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path[8..]
                : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
                : path;
        }
        finally
        {
            CloseHandle(copy);
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int informationClass, IntPtr information, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess,
        out IntPtr targetHandle, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(IntPtr handle, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
