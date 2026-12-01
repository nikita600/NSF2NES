namespace NSF2NES.Core.ApuCapture;

/// <summary>
/// Runs an NSF's Init/Play for every track at build time and records what the
/// APU write patcher needs: which ROM bytes executed as instructions, which
/// were read as data, which CPU RAM the song reads and writes, and every APU register
/// write with the instruction that made it.
/// </summary>
/// <remarks>
/// The memory map mirrors the Mapper 31 ROM, not an ideal NSF player: banks
/// are 4KB pages of the padded data (<see cref="SongIncGenerator.PadLength"/>),
/// initialized the same way song.inc's nsf_bankswitch_init is, except slot 7,
/// which holds the song's own page here (the ROM only swaps the driver page in
/// around our own code). PPU reads return a toggling vblank flag so Init
/// routines that wait for vblank terminate.
/// </remarks>
public sealed class NsfTracer : ICpuBus
{
    public const int BankSize = 0x1000;

    /// <summary>Lowest/highest APU register a patched store may target.</summary>
    public const ushort ApuFirst = 0x4000, ApuLast = 0x401F;

    private const ushort ReturnSentinel = 0x5000;
    private const int InitInstructionCap = 5_000_000;
    private const int PlayInstructionCap = 200_000;

    private readonly NsfHeader _header;
    private readonly byte[] _padded;
    private readonly int _bankCount;
    private readonly byte[] _ram = new byte[0x800];
    private readonly byte[] _wram = new byte[0x2000];
    private readonly int[] _banks = new int[8];
    private readonly Cpu6502 _cpu;
    private bool _ppuStatusToggle;

    /// <param name="nsfData">The NSF file's bytes past its 128-byte header.</param>
    public NsfTracer(NsfHeader header, ReadOnlySpan<byte> nsfData)
    {
        _header = header;
        int pad = SongIncGenerator.PadLength(header.LoadAddress);
        _bankCount = Math.Max(8, (pad + nsfData.Length + BankSize - 1) / BankSize);
        _padded = new byte[_bankCount * BankSize];
        nsfData.CopyTo(_padded.AsSpan(pad));
        _cpu = new Cpu6502(this);

        InstructionStart = new bool[_padded.Length];
        InstructionByte = new bool[_padded.Length];
        DataRead = new bool[_padded.Length];
    }

    /// <summary>Padded-data offsets where an executed instruction began.</summary>
    public bool[] InstructionStart { get; }

    /// <summary>Padded-data offsets covered by any executed instruction (opcode or operand).</summary>
    public bool[] InstructionByte { get; }

    /// <summary>Padded-data offsets read as data (not fetched as code).</summary>
    public bool[] DataRead { get; }

    /// <summary>CPU RAM ($0000-$07FF) addresses the song read (as data or as code).</summary>
    public bool[] RamRead { get; } = new bool[0x800];

    /// <summary>CPU RAM ($0000-$07FF) addresses the song wrote.</summary>
    public bool[] RamWritten { get; } = new bool[0x800];

    public bool RamTouched(int address) => RamRead[address] || RamWritten[address];

    /// <summary>
    /// APU register writes, keyed by where the writing instruction lives: a
    /// padded-data offset for code in ROM, or -1 - CPU address for code
    /// elsewhere (RAM). Values are the opcode that wrote.
    /// </summary>
    public Dictionary<int, byte> ApuWriters { get; } = [];

    /// <summary>Problems hit while tracing (unsupported opcode, runaway call), one line each.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>The song switched $F000-$FFFF to another page than it started with; the ROM can't follow that.</summary>
    public bool RebanksSlot7 { get; private set; }

    /// <summary>Called for every APU register write ($4000-$401F) with address and value, for verification.</summary>
    public Action<ushort, byte>? ApuWriteObserver { get; set; }

    /// <summary>Extra memory overlay at CPU RAM addresses, consulted before plain RAM (verification only).</summary>
    public (ushort Start, byte[] Bytes)? RamOverlay { get; set; }

    public byte PaddedByte(int offset) => _padded[offset];

    public byte[] SnapshotRam() => (byte[])_ram.Clone();

    /// <summary>Traces every track for <paramref name="framesPerSong"/> Play calls.</summary>
    public void TraceAllSongs(int framesPerSong)
    {
        for (int song = 0; song < _header.TotalSongs; song++)
        {
            TraceSong(song, framesPerSong);
        }
    }

    /// <summary>Traces one track (0-based) from a fresh Init.</summary>
    public void TraceSong(int song, int frames)
    {
        Array.Clear(_ram);
        Array.Clear(_wram);
        if (RamOverlay is { } overlay)
        {
            overlay.Bytes.CopyTo(_ram, overlay.Start);
        }

        for (int i = 0; i < 8; i++)
        {
            _banks[i] = InitialBank(i);
        }

        _cpu.S = 0xFD;
        if (!Call(_header.InitAddress, (byte)song, 0, InitInstructionCap, $"track {song + 1} Init"))
        {
            return;
        }

        for (int frame = 0; frame < frames; frame++)
        {
            if (!Call(_header.PlayAddress, _cpu.A, _cpu.X, PlayInstructionCap, $"track {song + 1} Play (frame {frame})"))
            {
                return;
            }
        }
    }

    private int InitialBank(int slot) =>
        (_header.UsesBankswitching ? _header.BankswitchInit[slot] : slot) % _bankCount;

    private bool Call(ushort address, byte a, byte x, int cap, string what)
    {
        _cpu.A = a;
        _cpu.X = x;
        _cpu.Y = 0;
        ushort ret = ReturnSentinel - 1;
        Write((ushort)(0x0100 | _cpu.S--), (byte)(ret >> 8));
        Write((ushort)(0x0100 | _cpu.S--), (byte)ret);
        _cpu.PC = address;

        for (int n = 0; n < cap; n++)
        {
            if (_cpu.PC == ReturnSentinel)
            {
                return true;
            }

            ushort pc = _cpu.PC;
            if (!_cpu.Step())
            {
                Warnings.Add($"{what}: unsupported opcode ${Read(pc, false):X2} at ${pc:X4}, trace stopped.");
                return false;
            }
        }

        Warnings.Add($"{what}: did not return within {cap} instructions, trace stopped.");
        return false;
    }

    private int RomOffset(ushort address) => _banks[(address - 0x8000) >> 12] * BankSize + (address & 0x0FFF);

    public byte Read(ushort address, bool fetch)
    {
        if (address >= 0x8000)
        {
            int offset = RomOffset(address);
            if (fetch)
            {
                MarkFetch(address, offset);
            }
            else
            {
                DataRead[offset] = true;
            }

            return _padded[offset];
        }

        if (address < 0x2000)
        {
            int ramAddr = address & 0x07FF;
            RamRead[ramAddr] = true;
            return _ram[ramAddr];
        }

        if (address >= 0x6000)
        {
            return _wram[address - 0x6000];
        }

        if (address < 0x4000 && (address & 7) == 2)
        {
            _ppuStatusToggle = !_ppuStatusToggle;
            return (byte)(_ppuStatusToggle ? 0x80 : 0x00);
        }

        return 0;
    }

    private void MarkFetch(ushort address, int offset)
    {
        if (address != _cpu.InstructionPc)
        {
            return; // operand byte, marked together with its opcode below
        }

        InstructionStart[offset] = true;
        int length = Cpu6502.InstructionLength(_padded[offset]);
        for (int i = 0; i < length && (ushort)(address + i) >= 0x8000; i++)
        {
            InstructionByte[RomOffset((ushort)(address + i))] = true;
        }
    }

    public void Write(ushort address, byte value)
    {
        if (address < 0x2000)
        {
            RamWritten[address & 0x07FF] = true;
            _ram[address & 0x07FF] = value;
        }
        else if (address is >= ApuFirst and <= ApuLast)
        {
            ushort pc = _cpu.InstructionPc;
            int key = pc >= 0x8000 ? RomOffset(pc) : -1 - pc;
            ApuWriters[key] = pc >= 0x8000 ? _padded[key] : pc < 0x2000 ? _ram[pc & 0x07FF] : (byte)0;
            ApuWriteObserver?.Invoke(address, value);
        }
        else if (address is >= 0x5FF8 and <= 0x5FFF)
        {
            _banks[address - 0x5FF8] = value % _bankCount;
            RebanksSlot7 |= address == 0x5FFF && _banks[7] != InitialBank(7);
        }
        else if (address is >= 0x6000 and < 0x8000)
        {
            _wram[address - 0x6000] = value;
        }
    }
}
