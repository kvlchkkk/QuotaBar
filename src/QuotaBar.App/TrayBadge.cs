using System.Buffers.Binary;
using System.Globalization;

namespace QuotaBar.App;

internal readonly record struct TrayBadge(int? Percent, string Tip)
{
    internal static TrayBadge Read(Card card, bool english)
    {
        var quota = new[] { card.Short, card.Weekly }
            .Where(m => m.Remaining.HasValue).OrderBy(m => m.Remaining).FirstOrDefault();
        var name = card.Alias.Length > 26 ? card.Alias[..25] + "…" : card.Alias;
        string demo = card.Live ? english ? "Local" : "Локально" : english ? "Demo" : "Демо";
        string reset = english ? "Reset" : "Сброс";
        string line = quota == null ? "—  " + card.Note :
            $"{quota.Label} · {quota.Text}   {reset} {quota.Date}";
        if (quota != null && card.Note.Length > 0) line += " · " + card.Note;
        string tip = $"QuotaBar · {demo} · {card.Service} · {name}\n{line}\n{card.Source}";
        return new(quota?.Remaining is decimal value ? (int)Math.Clamp(Math.Floor(value), 0, 100) : null,
            tip.Length <= 127 ? tip : tip[..126] + "…");
    }
}

internal static class TrayRaster
{
    // Five rows of three bits, aligned to physical pixels even at 16x16.
    private static readonly int[] Glyphs = [0x7B6F, 0x2C97, 0x73E7, 0x73CF, 0x5BC9,
        0x79CF, 0x79EF, 0x7249, 0x7BEF, 0x7BCF, 0x01C0];

    internal static byte[] Draw(int? percent, int size)
    {
        var pixels = new byte[size * size * 4];
        var digits = percent?.ToString(CultureInfo.InvariantCulture) ?? "-";
        int scale = Math.Max(1, (size + 4) / 16);
        if (percent == 100) scale = Math.Max(1, size / 16);
        int start = (size - (digits.Length * 4 - 1) * scale) / 2;
        int top = (size - 5 * scale) / 2;
        int accent = percent switch
        {
            null => 0xBDC3D8,
            >= 60 => 0x5CDBAD,
            >= 30 => 0xF2CB68,
            >= 10 => 0xFF9F64,
            _ => 0xFF798A
        };
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double dx = x + .5 - size / 2d, dy = y + .5 - size / 2d;
                double radius = Math.Sqrt(dx * dx + dy * dy);
                double alpha = Math.Clamp(size / 2d + .5 - radius, 0, 1);
                double angle = (Math.Atan2(dx, -dy) / Math.Tau + 1) % 1;
                bool ring = radius >= size * .39;
                int color = ring ? percent == null || angle < percent / 100d
                    ? accent : 0x555971 : 0x141521;
                int col = (x - start) / scale, row = (y - top) / scale;
                if (x >= start && y >= top && row < 5 && col / 4 < digits.Length && col % 4 < 3)
                {
                    char digit = digits[col / 4];
                    int glyph = Glyphs[digit == '-' ? 10 : digit - '0'];
                    if ((glyph & (1 << (14 - 3 * row - col % 4))) != 0)
                        color = percent == 0 ? accent : 0xFFFFFF;
                }
                int i = 4 * (y * size + x);
                if (alpha == 0) color = 0;
                pixels[i] = (byte)color;
                pixels[i + 1] = (byte)(color >> 8);
                pixels[i + 2] = (byte)(color >> 16);
                pixels[i + 3] = (byte)(255 * alpha);
            }
        return pixels;
    }

    internal static nint Create(int? percent, int size)
    {
        // A 32-bit icon DIB contains a bottom-up BGRA plane and a DWORD-aligned AND mask.
        var pixels = Draw(percent, size);
        var dib = new byte[40 + pixels.Length + ((size + 31) / 32 * 4) * size];
        BinaryPrimitives.WriteInt32LittleEndian(dib, 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), size);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), size * 2);
        dib[12] = 1;
        dib[14] = 32;
        for (int y = 0; y < size; y++)
            Buffer.BlockCopy(pixels, y * size * 4, dib, 40 + (size - y - 1) * size * 4, size * 4);
        return Native.CreateIconFromResourceEx(dib, dib.Length, true, 0x30000, size, size, 0);
    }
}
