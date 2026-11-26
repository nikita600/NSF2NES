using System.Text;

namespace NSF2NES.Core.ApuCapture;

/// <summary>One RAM routine that forwards a store to the APU and mirrors it into the shadow.</summary>
/// <param name="Opcode">The original store opcode (STA/STX/STY abs, STA abs,X / abs,Y).</param>
/// <param name="Register">The store's operand, $4000-$401F.</param>
/// <param name="Address">Where the routine lives in CPU RAM.</param>
public readonly record struct ApuShim(byte Opcode, ushort Register, ushort Address)
{
    public const int Size = 7; // store $40xx; store shadow+xx; rts

    public byte[] Encode(ushort shadowAddress)
    {
        ushort shadow = (ushort)(shadowAddress + (Register - NsfTracer.ApuFirst));
        return [Opcode, (byte)Register, (byte)(Register >> 8), Opcode, (byte)shadow, (byte)(shadow >> 8), 0x60];
    }
}

/// <summary>Result of <see cref="ApuWritePatcher.Plan"/>.</summary>
public sealed class ApuCapturePlan
{
    /// <summary>NSF data (past the header) to embed in the ROM, patched when <see cref="Enabled"/>.</summary>
    public required byte[] Data { get; init; }

    public required bool Enabled { get; init; }

    /// <summary>Start of the shim block in CPU RAM (meaningless when disabled).</summary>
    public required ushort ShimRamStart { get; init; }

    public required IReadOnlyList<ApuShim> Shims { get; init; }

    public required int PatchedSites { get; init; }

    /// <summary>APU-writing instructions that could not be patched (their writes won't reach the shadow).</summary>
    public required int UnpatchedSites { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }

    public int ShimRamSize => Shims.Count * ApuShim.Size;

    /// <summary>One-line summary for build logs.</summary>
    public string Summary => Enabled
        ? $"APU capture: {PatchedSites} store(s) patched, {UnpatchedSites} not patchable, " +
          $"{Shims.Count} shim(s) at ${ShimRamStart:X4}."
        : "APU capture disabled: " + string.Join(" ", Notes);
}

/// <summary>
/// Redirects an NSF's APU register stores through RAM shims so the player can
/// keep a shadow copy of the (write-only) APU registers.
/// </summary>
/// <remarks>
/// Only instructions the build-time trace (<see cref="NsfTracer"/>) actually
/// executed and saw writing $4000-$401F are touched, and only the 3-byte forms
/// STA/STX/STY abs and STA abs,X / abs,Y: each becomes JSR to a shim of the
/// same length, which repeats the store on the real register and on the
/// shadow, then returns. JSR/RTS leave A/X/Y and flags alone; the cost is two
/// stack bytes and ~18 cycles per write. Skipped: indirect stores, stores from
/// code running in RAM, instructions whose bytes are also read as data or
/// jumped into, and instructions straddling a 4KB bank boundary.
/// </remarks>
public static class ApuWritePatcher
{
    /// <summary>Shadow of $4000-$401F; must match APU_SHADOW in nes_player/core/main.s.</summary>
    public const ushort ShadowAddress = 0x02E0;

    /// <summary>The player's own RAM page: RAMCODE, BSS (oscilloscope state) and the shadow.</summary>
    private const ushort PlayerPage = 0x0200;

    /// <summary>RAM searched for a free shim block: above the player's own RAMCODE/shadow page.</summary>
    private const ushort SearchStart = 0x0300, SearchEnd = 0x0800;

    /// <summary>Bytes left untouched before the shim block, in case the song uses RAM the trace never reached.</summary>
    private const int Margin = 8;

    /// <summary>Default trace length: three minutes per track covers the loop of almost any song.</summary>
    public const int DefaultFramesPerSong = 60 * 180;

    /// <param name="nsfData">The NSF file's bytes past its 128-byte header.</param>
    public static ApuCapturePlan Plan(NsfHeader header, byte[] nsfData, int framesPerSong = DefaultFramesPerSong)
    {
        var tracer = new NsfTracer(header, nsfData);
        tracer.TraceAllSongs(framesPerSong);
        return Plan(header, nsfData, tracer);
    }

    public static ApuCapturePlan Plan(NsfHeader header, byte[] nsfData, NsfTracer tracer)
    {
        var notes = new List<string>(tracer.Warnings);
        int pad = SongIncGenerator.PadLength(header.LoadAddress);

        if (Enumerable.Range(PlayerPage, 0x100).Any(a => tracer.RamTouched[a]))
        {
            notes.Add($"the song uses RAM at ${PlayerPage:X4}-${PlayerPage + 0xFF:X4}, reserved by the player.");
            return Disabled(nsfData, notes);
        }

        var sites = new List<(int Offset, byte Opcode, ushort Register)>();
        int unpatched = 0;
        foreach ((int offset, byte opcode) in tracer.ApuWriters.OrderBy(w => w.Key))
        {
            if (TryGetSite(tracer, offset, opcode, out ushort register))
            {
                sites.Add((offset, opcode, register));
            }
            else
            {
                unpatched++;
            }
        }

        if (sites.Count == 0)
        {
            notes.Add("no patchable APU stores found.");
            return Disabled(nsfData, notes, unpatched);
        }

        var shimKeys = sites.Select(s => (s.Opcode, s.Register)).Distinct().Order().ToList();
        int blockSize = shimKeys.Count * ApuShim.Size;
        if (FindFreeRam(tracer.RamTouched, blockSize) is not { } start)
        {
            notes.Add($"no {blockSize}-byte span of RAM the song leaves unused.");
            return Disabled(nsfData, notes, unpatched);
        }

        var shims = shimKeys
            .Select((k, i) => new ApuShim(k.Opcode, k.Register, (ushort)(start + i * ApuShim.Size)))
            .ToList();
        var shimByKey = shims.ToDictionary(s => (s.Opcode, s.Register), s => s.Address);

        byte[] padded = new byte[pad + nsfData.Length];
        nsfData.CopyTo(padded, pad);
        foreach (var site in sites)
        {
            ushort target = shimByKey[(site.Opcode, site.Register)];
            padded[site.Offset] = 0x20; // JSR
            padded[site.Offset + 1] = (byte)target;
            padded[site.Offset + 2] = (byte)(target >> 8);
        }

        return new ApuCapturePlan
        {
            Data = padded[pad..],
            Enabled = true,
            ShimRamStart = start,
            Shims = shims,
            PatchedSites = sites.Count,
            UnpatchedSites = unpatched,
            Notes = notes,
        };
    }

    /// <summary>ca65 source for the shim block (segment APUSHIM, run address <see cref="ApuCapturePlan.ShimRamStart"/>).</summary>
    public static string GenerateShimSource(ApuCapturePlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine(".segment \"APUSHIM\"");
        foreach (ApuShim shim in plan.Shims)
        {
            string mnemonic = shim.Opcode switch
            {
                0x8C => "sty", 0x8E => "stx", _ => "sta",
            };
            string index = shim.Opcode switch
            {
                0x9D => ",x", 0x99 => ",y", _ => "",
            };
            ushort shadow = (ushort)(ShadowAddress + (shim.Register - NsfTracer.ApuFirst));
            sb.AppendLine($"    .assert * = ${shim.Address:X4}, error, \"APU shim moved\"");
            sb.AppendLine($"    {mnemonic} ${shim.Register:X4}{index}");
            sb.AppendLine($"    {mnemonic} ${shadow:X4}{index}");
            sb.AppendLine("    rts");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Re-traces the patched data with the shims in RAM and checks that the
    /// APU sees exactly the same writes as with the original data, and that
    /// the shadow ends up equal to the last value written to each register.
    /// Returns null on success, otherwise a description of the first mismatch.
    /// </summary>
    public static string? Verify(NsfHeader header, byte[] nsfData, ApuCapturePlan plan, int framesPerSong)
    {
        if (!plan.Enabled)
        {
            return null;
        }

        int shadowLength = NsfTracer.ApuLast - NsfTracer.ApuFirst + 1;
        ushort overlayStart = ShadowAddress;
        byte[] overlay = new byte[plan.ShimRamStart + plan.ShimRamSize - overlayStart];
        foreach (ApuShim shim in plan.Shims)
        {
            shim.Encode(ShadowAddress).CopyTo(overlay, shim.Address - overlayStart);
        }

        for (int song = 0; song < header.TotalSongs; song++)
        {
            var expected = new List<(ushort, byte)>();
            var original = new NsfTracer(header, nsfData) { ApuWriteObserver = (a, v) => expected.Add((a, v)) };
            original.TraceSong(song, framesPerSong);

            var actual = new List<(ushort, byte)>();
            var shadow = new byte[shadowLength];
            var patched = new NsfTracer(header, plan.Data)
            {
                ApuWriteObserver = (a, v) => { actual.Add((a, v)); shadow[a - NsfTracer.ApuFirst] = v; },
                RamOverlay = (overlayStart, overlay),
            };
            patched.TraceSong(song, framesPerSong);

            int common = Math.Min(expected.Count, actual.Count);
            for (int i = 0; i < common; i++)
            {
                if (expected[i] != actual[i])
                {
                    return $"track {song + 1}: APU write #{i} differs " +
                        $"(${expected[i].Item1:X4}=${expected[i].Item2:X2} vs ${actual[i].Item1:X4}=${actual[i].Item2:X2}).";
                }
            }

            if (expected.Count != actual.Count)
            {
                return $"track {song + 1}: {expected.Count} APU writes originally, {actual.Count} patched.";
            }

            // With unpatched stores some registers legitimately lag behind.
            if (plan.UnpatchedSites > 0)
            {
                continue;
            }

            byte[] ram = patched.SnapshotRam();
            for (int r = 0; r < shadowLength; r++)
            {
                if (ram[ShadowAddress + r] != shadow[r])
                {
                    return $"track {song + 1}: shadow of ${NsfTracer.ApuFirst + r:X4} is ${ram[ShadowAddress + r]:X2}, APU has ${shadow[r]:X2}.";
                }
            }
        }

        return null;
    }

    private static bool TryGetSite(NsfTracer tracer, int offset, byte opcode, out ushort register)
    {
        register = 0;
        if (offset < 0 || opcode is not (0x8C or 0x8D or 0x8E or 0x9D or 0x99))
        {
            return false; // code in RAM, or an indirect / read-modify-write store
        }

        if ((offset & (NsfTracer.BankSize - 1)) > NsfTracer.BankSize - 3)
        {
            return false; // straddles a bank boundary
        }

        for (int i = 0; i < 3; i++)
        {
            if (tracer.DataRead[offset + i] || (i > 0 && tracer.InstructionStart[offset + i]))
            {
                return false;
            }
        }

        register = (ushort)(tracer.PaddedByte(offset + 1) | (tracer.PaddedByte(offset + 2) << 8));
        return register is >= NsfTracer.ApuFirst and <= NsfTracer.ApuLast;
    }

    /// <summary>Start of the largest untouched span in $0300-$07FF, if it fits the block plus margin.</summary>
    private static ushort? FindFreeRam(bool[] touched, int size)
    {
        int bestStart = -1, bestLength = 0;
        int runStart = SearchStart;
        for (int a = SearchStart; a <= SearchEnd; a++)
        {
            if (a == SearchEnd || touched[a])
            {
                int length = a - runStart;
                if (length > bestLength)
                {
                    bestStart = runStart;
                    bestLength = length;
                }

                runStart = a + 1;
            }
        }

        if (bestLength < size)
        {
            return null;
        }

        int margin = Math.Min(Margin, bestLength - size);
        return (ushort)(bestStart + margin);
    }

    private static ApuCapturePlan Disabled(byte[] nsfData, List<string> notes, int unpatched = 0) => new()
    {
        Data = nsfData,
        Enabled = false,
        ShimRamStart = 0,
        Shims = [],
        PatchedSites = 0,
        UnpatchedSites = unpatched,
        Notes = notes,
    };
}
