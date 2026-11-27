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

    /// <summary>Shadow of $4000-$401F in CPU RAM; must match APU_SHADOW (song.inc).</summary>
    public required ushort ShadowAddress { get; init; }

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

/// <summary>Patchable APU stores found by <see cref="ApuWritePatcher.FindSites"/>.</summary>
public sealed class ApuPatchSites
{
    internal List<(int Offset, byte Opcode, ushort Register)> Sites { get; init; } = [];

    /// <summary>One shim per distinct (opcode, register) pair, in shim order.</summary>
    public required IReadOnlyList<(byte Opcode, ushort Register)> ShimKeys { get; init; }

    public required int Unpatched { get; init; }

    /// <summary>Tracer warnings and reasons capture can't be enabled.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    public int ShimRamSize => ShimKeys.Count * ApuShim.Size;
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
/// jumped into, and instructions straddling a 4KB bank boundary. Where the
/// shadow and shims go is up to the caller (<see cref="PlayerRamAllocator"/>).
/// </remarks>
public static class ApuWritePatcher
{
    /// <summary>Default trace length: three minutes per track covers the loop of almost any song.</summary>
    public const int DefaultFramesPerSong = 60 * 180;

    public static ApuPatchSites FindSites(NsfTracer tracer)
    {
        var notes = new List<string>(tracer.Warnings);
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
        }

        return new ApuPatchSites
        {
            Sites = sites,
            ShimKeys = sites.Select(s => (s.Opcode, s.Register)).Distinct().Order().ToList(),
            Unpatched = unpatched,
            Notes = notes,
        };
    }

    /// <summary>Patches every site to JSR its shim; shims are laid out from <paramref name="shimStart"/>.</summary>
    /// <param name="nsfData">The NSF file's bytes past its 128-byte header.</param>
    public static ApuCapturePlan Plan(
        NsfHeader header, byte[] nsfData, ApuPatchSites sites, ushort shadowAddress, ushort shimStart)
    {
        if (sites.Sites.Count == 0)
        {
            return Disabled(nsfData, sites.Notes, sites.Unpatched);
        }

        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        var shims = sites.ShimKeys
            .Select((k, i) => new ApuShim(k.Opcode, k.Register, (ushort)(shimStart + i * ApuShim.Size)))
            .ToList();
        var shimByKey = shims.ToDictionary(s => (s.Opcode, s.Register), s => s.Address);

        byte[] padded = new byte[pad + nsfData.Length];
        nsfData.CopyTo(padded, pad);
        foreach (var site in sites.Sites)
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
            ShadowAddress = shadowAddress,
            ShimRamStart = shimStart,
            Shims = shims,
            PatchedSites = sites.Sites.Count,
            UnpatchedSites = sites.Unpatched,
            Notes = sites.Notes,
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
            ushort shadow = (ushort)(plan.ShadowAddress + (shim.Register - NsfTracer.ApuFirst));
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
        ushort shadowAddress = plan.ShadowAddress;
        int overlayStart = Math.Min(shadowAddress, plan.ShimRamStart);
        int overlayEnd = Math.Max(shadowAddress + shadowLength, plan.ShimRamStart + plan.ShimRamSize);
        byte[] overlay = new byte[overlayEnd - overlayStart];
        foreach (ApuShim shim in plan.Shims)
        {
            shim.Encode(shadowAddress).CopyTo(overlay, shim.Address - overlayStart);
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
                RamOverlay = ((ushort)overlayStart, overlay),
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
                if (ram[shadowAddress + r] != shadow[r])
                {
                    return $"track {song + 1}: shadow of ${NsfTracer.ApuFirst + r:X4} is ${ram[shadowAddress + r]:X2}, APU has ${shadow[r]:X2}.";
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

    public static ApuCapturePlan Disabled(byte[] nsfData, IReadOnlyList<string> notes, int unpatched = 0) => new()
    {
        Data = nsfData,
        Enabled = false,
        ShadowAddress = 0,
        ShimRamStart = 0,
        Shims = [],
        PatchedSites = 0,
        UnpatchedSites = unpatched,
        Notes = notes,
    };
}
