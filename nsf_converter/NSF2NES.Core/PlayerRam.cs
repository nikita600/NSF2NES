using System.Globalization;
using NSF2NES.Core.ApuCapture;

namespace NSF2NES.Core;

/// <summary>User overrides for where the player keeps its state; null = pick from the trace.</summary>
/// <param name="RamBase">Start of the player's RAM block ($0100-$07FF).</param>
/// <param name="ZpBase">Start of the player's zero-page pointers ($00-$FC).</param>
public sealed record PlayerRamOptions(ushort? RamBase = null, byte? ZpBase = null)
{
    public static readonly PlayerRamOptions Auto = new();

    /// <summary>Parses "$0600", "0x0600" or "0600" (hex). Empty or "auto" gives null.</summary>
    public static bool TryParseAddress(string? text, int max, out int? value)
    {
        value = null;
        string s = (text ?? "").Trim();
        if (s.Length == 0 || s.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (s.StartsWith('$'))
        {
            s = s[1..];
        }
        else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            s = s[2..];
        }

        if (!int.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int v) || v > max)
        {
            return false;
        }

        value = v;
        return true;
    }
}

/// <summary>
/// Where the player's own state lives in CPU RAM: one contiguous block
/// (<see cref="RamBase"/>, <see cref="RamSize"/> bytes - layout per mapper,
/// see the cfg generators) plus <see cref="ZpSize"/> zero-page bytes for the
/// two pointers indirect addressing needs.
/// </summary>
public sealed record PlayerRamLayout(ushort RamBase, int RamSize, byte ZpBase)
{
    public const int ZpSize = 4;

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The pre-allocator layout ($0200, $00); used when no trace is available.</summary>
    public static PlayerRamLayout Default(int ramSize) => new(0x0200, ramSize, 0x00);

    public string Summary =>
        $"Player RAM: ${RamBase:X4}-${RamBase + RamSize - 1:X4}, zero page ${ZpBase:X2}-${ZpBase + ZpSize - 1:X2}." +
        string.Concat(Notes.Select(n => " " + n));
}

/// <summary>
/// Picks player RAM the song leaves alone, from a build-time trace
/// (<see cref="NsfTracer"/>). The RAM block holds state that must survive
/// Init/Play calls, so it needs bytes the song never reads or writes. The
/// zero-page pointers are scratch that is set before every use and never
/// live across a call into the song, so bytes the song only writes are fine.
///
/// The block goes in $0200-$07FF when it fits. Some songs clear all of that
/// in Init (Gimmick!), so the fallback is the bottom of the stack page, kept
/// <see cref="StackMargin"/> bytes below the deepest stack byte the trace saw:
/// the player calls Init/Play a few bytes deeper than the trace does.
/// </summary>
public static class PlayerRamAllocator
{
    private const int ZpSize = PlayerRamLayout.ZpSize;

    /// <summary>RAM the block may use, overrides included: everything above zero page.</summary>
    public const int RamFirst = 0x0100, RamEnd = 0x0800;

    /// <summary>Preferred RAM, above the stack page.</summary>
    private const int MainFirst = 0x0200;

    /// <summary>Gap kept to RAM the song uses, in case the trace missed a neighbouring byte.</summary>
    private const int Margin = 8;

    /// <summary>Gap kept below the deepest traced stack byte.</summary>
    private const int StackMargin = 32;

    /// <summary>Like <see cref="TryAllocate"/>, but throws when the block doesn't fit.</summary>
    public static PlayerRamLayout Allocate(NsfTracer tracer, int ramSize, PlayerRamOptions options) =>
        TryAllocate(tracer, ramSize, options)
        ?? throw new InvalidOperationException(options.RamBase is { } b
            ? $"player RAM block (${ramSize:X} bytes) at ${b:X4} runs past ${RamEnd - 1:X4}."
            : $"no {ramSize}-byte span of RAM the song leaves unused; set the player RAM address by hand.");

    /// <summary>Null when the RAM block doesn't fit (no free span, or the override runs past $07FF).</summary>
    public static PlayerRamLayout? TryAllocate(NsfTracer tracer, int ramSize, PlayerRamOptions options)
    {
        var notes = new List<string>();

        ushort ramBase;
        if (options.RamBase is { } b)
        {
            if (b < RamFirst)
            {
                throw new InvalidOperationException($"player RAM address ${b:X4} is in zero page (min ${RamFirst:X4}).");
            }

            if (b + ramSize > RamEnd)
            {
                return null;
            }

            ramBase = b;
            if (Enumerable.Range(b, ramSize).Where(tracer.RamTouched).Select(a => (int?)a).FirstOrDefault() is { } hit)
            {
                notes.Add($"Warning: the song uses ${hit:X4}, inside the player RAM block.");
            }
        }
        else if (FindTop(MainFirst, RamEnd, ramSize, Margin, 16, tracer.RamTouched) is { } found)
        {
            ramBase = (ushort)found;
        }
        else if (FindTop(RamFirst, StackLimit(tracer), ramSize, 0, 16, tracer.RamTouched) is { } inStack)
        {
            ramBase = (ushort)inStack;
            notes.Add("In the stack page: the song leaves no room above it.");
        }
        else
        {
            return null;
        }

        byte zpBase;
        if (options.ZpBase is { } z)
        {
            if (z + ZpSize > 0x100)
            {
                throw new InvalidOperationException($"zero-page address ${z:X2} leaves no room for {ZpSize} bytes (max ${0x100 - ZpSize:X2}).");
            }

            zpBase = z;
            if (Enumerable.Range(z, ZpSize).Where(a => tracer.RamRead[a]).Select(a => (int?)a).FirstOrDefault() is { } hit)
            {
                notes.Add($"Warning: the song reads ${hit:X2}, one of the player's zero-page bytes.");
            }
        }
        else
        {
            zpBase = (byte)(FindTop(0, 0x100, ZpSize, 0, 1, a => tracer.RamRead[a])
                ?? throw new InvalidOperationException(
                    $"no {ZpSize} zero-page bytes the song never reads; set the zero-page address by hand."));
        }

        if (tracer.Warnings.Count > 0 && (options.RamBase is null || options.ZpBase is null))
        {
            notes.Add("Trace incomplete, automatic placement may overlap RAM the song uses.");
        }

        return new PlayerRamLayout(ramBase, ramSize, zpBase) { Notes = notes };
    }

    /// <summary>End of the usable bottom of the stack page.</summary>
    private static int StackLimit(NsfTracer tracer)
    {
        int deepest = Enumerable.Range(RamFirst, 0x100).FirstOrDefault(tracer.RamTouched, MainFirst);
        return Math.Max(RamFirst, deepest - StackMargin);
    }

    /// <summary>
    /// Highest start (aligned down to <paramref name="align"/>) for a
    /// <paramref name="size"/>-byte block inside the largest unused run in
    /// [first, end), keeping up to <paramref name="margin"/> bytes from used
    /// RAM on both sides. Top of the run because sound engines tend to fill
    /// RAM upward, so growth the trace missed is more likely below.
    /// </summary>
    private static int? FindTop(int first, int end, int size, int margin, int align, Func<int, bool> used)
    {
        int bestStart = 0, bestLength = 0;
        int runStart = first;
        for (int a = first; a <= end; a++)
        {
            if (a == end || used(a))
            {
                if (a - runStart > bestLength)
                {
                    bestStart = runStart;
                    bestLength = a - runStart;
                }

                runStart = a + 1;
            }
        }

        if (bestLength < size)
        {
            return null;
        }

        int bestEnd = bestStart + bestLength;
        int m = Math.Min(margin, (bestLength - size) / 2);
        int start = (bestEnd - m - size) / align * align;
        return start >= bestStart + m ? start : bestEnd - m - size;
    }
}
