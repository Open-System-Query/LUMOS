using System.Text;

namespace LUMOS.Sdk;

public enum LumosClipboardKind : Byte
{
    Empty = 0,
    Text = 1,
    ImagePng = 2,
    FilePath = 3
}

public sealed record LumosClipboardData(
    LumosClipboardKind Kind,
    String? Text = null,
    Byte[]? ImagePngBytes = null,
    String? FilePath = null,
    Boolean IsCut = false);

public sealed record LumosContextMenuItem(
    String Id,
    String Label,
    Int32 Glyph = 0,
    Boolean IsDanger = false);

/// <summary>
/// Shared OS clipboard supporting plain text, PNG images, and file/folder copy-cut operations,
/// with automatic bidirectional synchronization to connected LUMOS-Companion hosts.
/// </summary>
public static class LumosClipboardStore
{
    private static readonly Object Sync = new();
    private static LumosClipboardData _current = new(LumosClipboardKind.Empty);

    public static event Action<LumosClipboardData>? LocalChanged;

    public static LumosClipboardData Current
    {
        get
        {
            lock (Sync) return _current;
        }
    }

    public static void SetText(String text, Boolean fromRemote = false)
    {
        if (text is null) return;
        LumosClipboardData next = new(LumosClipboardKind.Text, Text: text);
        lock (Sync) _current = next;
        if (!fromRemote) LocalChanged?.Invoke(next);
    }

    public static void SetImagePng(Byte[] pngBytes, String? sourcePath = null, Boolean fromRemote = false)
    {
        if (pngBytes is null || pngBytes.Length < 8) return;
        LumosClipboardData next = new(LumosClipboardKind.ImagePng, ImagePngBytes: pngBytes, FilePath: sourcePath);
        lock (Sync) _current = next;
        if (!fromRemote) LocalChanged?.Invoke(next);
    }

    public static void SetFile(String path, Boolean isCut = false)
    {
        if (String.IsNullOrWhiteSpace(path)) return;
        LumosClipboardData next = new(LumosClipboardKind.FilePath, FilePath: path, IsCut: isCut);
        lock (Sync) _current = next;
        LocalChanged?.Invoke(next);
    }

    public static void SetFromRemote(Byte kind, Byte[] payload)
    {
        if (payload is null || payload.Length == 0) return;
        if (kind == (Byte)LumosClipboardKind.Text)
        {
            String text = Encoding.UTF8.GetString(payload);
            SetText(text, fromRemote: true);
        }
        else if (kind == (Byte)LumosClipboardKind.ImagePng)
        {
            SetImagePng(payload, sourcePath: null, fromRemote: true);
        }
    }
}
