using System.Text;

namespace Rlyeh.Localizer.Core;

// Record files are optional. Never truncate a locked, damaged or read-only file.
internal sealed class LocalJournal : IDisposable
{
    private StreamWriter? writer;
    private readonly Action<string> warn;
    private readonly string name;
    private const int Limit = 512 * 1024;

    internal LocalJournal(string? path, string name, Func<string,bool> accept, Action<string> warn)
    {
        this.warn = warn;
        this.name = name;
        if (path == null) return;
        int rejected = 0;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool separate = false;
            if (File.Exists(path))
            {
                using var input = new StreamReader(path, Encoding.UTF8);
                var row = new StringBuilder();
                bool overflow = false;
                void FlushRow()
                {
                    if (overflow || (row.Length > 0 && !accept(row.ToString()))) rejected++;
                    overflow = false;
                    row.Clear();
                }
                int c;
                while ((c = input.Read()) != -1)
                {
                    if (c == '\n') FlushRow();
                    else if (row.Length >= Limit) overflow = true;
                    else if (!overflow) row.Append((char)c);
                }
                separate = row.Length != 0 || overflow;
                if (separate) FlushRow();
            }
            if (rejected > 0) warn($"{name}: ignored {rejected} malformed rows");
            writer = new StreamWriter(path, true, new UTF8Encoding(false)) { AutoFlush = true };
            if (separate) writer.WriteLine();
        }
        catch (Exception ex) when (IsFileError(ex)) { Disable(ex); }
    }
    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException;
    private void Disable(Exception ex)
    {
        Dispose();
        warn($"{name}: disk unavailable ({ex.GetType().Name}), continuing in memory");
    }
    internal void Append(string row)
    {
        if (writer == null || row.Length > Limit) return;
        try { writer.WriteLine(row); }
        catch (Exception ex) when (IsFileError(ex)) { Disable(ex); }
    }
    public void Dispose()
    {
        var old = writer;
        writer = null;
        try { old?.Dispose(); } catch (Exception ex) when (IsFileError(ex)) { }
    }
}
