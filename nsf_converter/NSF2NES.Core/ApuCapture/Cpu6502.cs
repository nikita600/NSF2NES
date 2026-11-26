namespace NSF2NES.Core.ApuCapture;

/// <summary>Memory seen by <see cref="Cpu6502"/>.</summary>
public interface ICpuBus
{
    /// <param name="fetch">True for opcode/operand fetches, false for data reads.</param>
    byte Read(ushort address, bool fetch);

    void Write(ushort address, byte value);
}

/// <summary>
/// Minimal NMOS 6502 interpreter used only to trace NSF code at build time:
/// official opcodes plus the common unofficial NOPs, no cycle timing, no
/// decimal mode (the 2A03 has none), no interrupts.
/// </summary>
public sealed class Cpu6502(ICpuBus bus)
{
    private const byte FlagC = 0x01, FlagZ = 0x02, FlagI = 0x04, FlagD = 0x08,
        FlagB = 0x10, FlagU = 0x20, FlagV = 0x40, FlagN = 0x80;

    public byte A, X, Y, S = 0xFD, P = FlagU | FlagI;
    public ushort PC;

    /// <summary>Address of the instruction currently executing.</summary>
    public ushort InstructionPc { get; private set; }

    /// <summary>Executes one instruction. Returns false on an opcode this interpreter doesn't support (PC is left on it).</summary>
    public bool Step()
    {
        InstructionPc = PC;
        byte op = Fetch();
        switch (op)
        {
            // Loads / stores
            case 0xA9: Lda(Fetch()); break;
            case 0xA5: Lda(Rd(Zp())); break;
            case 0xB5: Lda(Rd(ZpX())); break;
            case 0xAD: Lda(Rd(Abs())); break;
            case 0xBD: Lda(Rd(AbsX())); break;
            case 0xB9: Lda(Rd(AbsY())); break;
            case 0xA1: Lda(Rd(IndX())); break;
            case 0xB1: Lda(Rd(IndY())); break;
            case 0xA2: X = Nz(Fetch()); break;
            case 0xA6: X = Nz(Rd(Zp())); break;
            case 0xB6: X = Nz(Rd(ZpY())); break;
            case 0xAE: X = Nz(Rd(Abs())); break;
            case 0xBE: X = Nz(Rd(AbsY())); break;
            case 0xA0: Y = Nz(Fetch()); break;
            case 0xA4: Y = Nz(Rd(Zp())); break;
            case 0xB4: Y = Nz(Rd(ZpX())); break;
            case 0xAC: Y = Nz(Rd(Abs())); break;
            case 0xBC: Y = Nz(Rd(AbsX())); break;
            case 0x85: Wr(Zp(), A); break;
            case 0x95: Wr(ZpX(), A); break;
            case 0x8D: Wr(Abs(), A); break;
            case 0x9D: Wr(AbsX(), A); break;
            case 0x99: Wr(AbsY(), A); break;
            case 0x81: Wr(IndX(), A); break;
            case 0x91: Wr(IndY(), A); break;
            case 0x86: Wr(Zp(), X); break;
            case 0x96: Wr(ZpY(), X); break;
            case 0x8E: Wr(Abs(), X); break;
            case 0x84: Wr(Zp(), Y); break;
            case 0x94: Wr(ZpX(), Y); break;
            case 0x8C: Wr(Abs(), Y); break;

            // Transfers / stack
            case 0xAA: X = Nz(A); break;
            case 0xA8: Y = Nz(A); break;
            case 0x8A: A = Nz(X); break;
            case 0x98: A = Nz(Y); break;
            case 0xBA: X = Nz(S); break;
            case 0x9A: S = X; break;
            case 0x48: Push(A); break;
            case 0x68: A = Nz(Pull()); break;
            case 0x08: Push((byte)(P | FlagB | FlagU)); break;
            case 0x28: P = (byte)((Pull() & ~FlagB) | FlagU); break;

            // Logic / arithmetic
            case 0x29: Lda((byte)(A & Fetch())); break;
            case 0x25: Lda((byte)(A & Rd(Zp()))); break;
            case 0x35: Lda((byte)(A & Rd(ZpX()))); break;
            case 0x2D: Lda((byte)(A & Rd(Abs()))); break;
            case 0x3D: Lda((byte)(A & Rd(AbsX()))); break;
            case 0x39: Lda((byte)(A & Rd(AbsY()))); break;
            case 0x21: Lda((byte)(A & Rd(IndX()))); break;
            case 0x31: Lda((byte)(A & Rd(IndY()))); break;
            case 0x09: Lda((byte)(A | Fetch())); break;
            case 0x05: Lda((byte)(A | Rd(Zp()))); break;
            case 0x15: Lda((byte)(A | Rd(ZpX()))); break;
            case 0x0D: Lda((byte)(A | Rd(Abs()))); break;
            case 0x1D: Lda((byte)(A | Rd(AbsX()))); break;
            case 0x19: Lda((byte)(A | Rd(AbsY()))); break;
            case 0x01: Lda((byte)(A | Rd(IndX()))); break;
            case 0x11: Lda((byte)(A | Rd(IndY()))); break;
            case 0x49: Lda((byte)(A ^ Fetch())); break;
            case 0x45: Lda((byte)(A ^ Rd(Zp()))); break;
            case 0x55: Lda((byte)(A ^ Rd(ZpX()))); break;
            case 0x4D: Lda((byte)(A ^ Rd(Abs()))); break;
            case 0x5D: Lda((byte)(A ^ Rd(AbsX()))); break;
            case 0x59: Lda((byte)(A ^ Rd(AbsY()))); break;
            case 0x41: Lda((byte)(A ^ Rd(IndX()))); break;
            case 0x51: Lda((byte)(A ^ Rd(IndY()))); break;
            case 0x69: Adc(Fetch()); break;
            case 0x65: Adc(Rd(Zp())); break;
            case 0x75: Adc(Rd(ZpX())); break;
            case 0x6D: Adc(Rd(Abs())); break;
            case 0x7D: Adc(Rd(AbsX())); break;
            case 0x79: Adc(Rd(AbsY())); break;
            case 0x61: Adc(Rd(IndX())); break;
            case 0x71: Adc(Rd(IndY())); break;
            case 0xE9: case 0xEB: Adc((byte)~Fetch()); break;
            case 0xE5: Adc((byte)~Rd(Zp())); break;
            case 0xF5: Adc((byte)~Rd(ZpX())); break;
            case 0xED: Adc((byte)~Rd(Abs())); break;
            case 0xFD: Adc((byte)~Rd(AbsX())); break;
            case 0xF9: Adc((byte)~Rd(AbsY())); break;
            case 0xE1: Adc((byte)~Rd(IndX())); break;
            case 0xF1: Adc((byte)~Rd(IndY())); break;
            case 0xC9: Cmp(A, Fetch()); break;
            case 0xC5: Cmp(A, Rd(Zp())); break;
            case 0xD5: Cmp(A, Rd(ZpX())); break;
            case 0xCD: Cmp(A, Rd(Abs())); break;
            case 0xDD: Cmp(A, Rd(AbsX())); break;
            case 0xD9: Cmp(A, Rd(AbsY())); break;
            case 0xC1: Cmp(A, Rd(IndX())); break;
            case 0xD1: Cmp(A, Rd(IndY())); break;
            case 0xE0: Cmp(X, Fetch()); break;
            case 0xE4: Cmp(X, Rd(Zp())); break;
            case 0xEC: Cmp(X, Rd(Abs())); break;
            case 0xC0: Cmp(Y, Fetch()); break;
            case 0xC4: Cmp(Y, Rd(Zp())); break;
            case 0xCC: Cmp(Y, Rd(Abs())); break;
            case 0x24: Bit(Rd(Zp())); break;
            case 0x2C: Bit(Rd(Abs())); break;

            // Increments / decrements
            case 0xE6: Rmw(Zp(), v => Nz((byte)(v + 1))); break;
            case 0xF6: Rmw(ZpX(), v => Nz((byte)(v + 1))); break;
            case 0xEE: Rmw(Abs(), v => Nz((byte)(v + 1))); break;
            case 0xFE: Rmw(AbsX(), v => Nz((byte)(v + 1))); break;
            case 0xC6: Rmw(Zp(), v => Nz((byte)(v - 1))); break;
            case 0xD6: Rmw(ZpX(), v => Nz((byte)(v - 1))); break;
            case 0xCE: Rmw(Abs(), v => Nz((byte)(v - 1))); break;
            case 0xDE: Rmw(AbsX(), v => Nz((byte)(v - 1))); break;
            case 0xE8: X = Nz((byte)(X + 1)); break;
            case 0xC8: Y = Nz((byte)(Y + 1)); break;
            case 0xCA: X = Nz((byte)(X - 1)); break;
            case 0x88: Y = Nz((byte)(Y - 1)); break;

            // Shifts / rotates
            case 0x0A: A = Asl(A); break;
            case 0x06: Rmw(Zp(), Asl); break;
            case 0x16: Rmw(ZpX(), Asl); break;
            case 0x0E: Rmw(Abs(), Asl); break;
            case 0x1E: Rmw(AbsX(), Asl); break;
            case 0x4A: A = Lsr(A); break;
            case 0x46: Rmw(Zp(), Lsr); break;
            case 0x56: Rmw(ZpX(), Lsr); break;
            case 0x4E: Rmw(Abs(), Lsr); break;
            case 0x5E: Rmw(AbsX(), Lsr); break;
            case 0x2A: A = Rol(A); break;
            case 0x26: Rmw(Zp(), Rol); break;
            case 0x36: Rmw(ZpX(), Rol); break;
            case 0x2E: Rmw(Abs(), Rol); break;
            case 0x3E: Rmw(AbsX(), Rol); break;
            case 0x6A: A = Ror(A); break;
            case 0x66: Rmw(Zp(), Ror); break;
            case 0x76: Rmw(ZpX(), Ror); break;
            case 0x6E: Rmw(Abs(), Ror); break;
            case 0x7E: Rmw(AbsX(), Ror); break;

            // Jumps / branches
            case 0x4C: PC = Abs(); break;
            case 0x6C:
            {
                ushort ptr = Abs();
                // NMOS page-wrap bug: the high byte comes from the same page.
                ushort hiAddr = (ushort)((ptr & 0xFF00) | ((ptr + 1) & 0x00FF));
                PC = (ushort)(Rd(ptr) | (Rd(hiAddr) << 8));
                break;
            }
            case 0x20:
            {
                ushort target = Abs();
                ushort ret = (ushort)(PC - 1);
                Push((byte)(ret >> 8));
                Push((byte)ret);
                PC = target;
                break;
            }
            case 0x60:
            {
                byte lo = Pull();
                byte hi = Pull();
                PC = (ushort)(((hi << 8) | lo) + 1);
                break;
            }
            case 0x40:
            {
                P = (byte)((Pull() & ~FlagB) | FlagU);
                byte lo = Pull();
                byte hi = Pull();
                PC = (ushort)((hi << 8) | lo);
                break;
            }
            case 0x10: Branch((P & FlagN) == 0); break;
            case 0x30: Branch((P & FlagN) != 0); break;
            case 0x50: Branch((P & FlagV) == 0); break;
            case 0x70: Branch((P & FlagV) != 0); break;
            case 0x90: Branch((P & FlagC) == 0); break;
            case 0xB0: Branch((P & FlagC) != 0); break;
            case 0xD0: Branch((P & FlagZ) == 0); break;
            case 0xF0: Branch((P & FlagZ) != 0); break;

            // Flags
            case 0x18: P &= unchecked((byte)~FlagC); break;
            case 0x38: P |= FlagC; break;
            case 0x58: P &= unchecked((byte)~FlagI); break;
            case 0x78: P |= FlagI; break;
            case 0xB8: P &= unchecked((byte)~FlagV); break;
            case 0xD8: P &= unchecked((byte)~FlagD); break;
            case 0xF8: P |= FlagD; break;

            // NOPs, official and unofficial
            case 0xEA: case 0x1A: case 0x3A: case 0x5A: case 0x7A: case 0xDA: case 0xFA: break;
            case 0x80: case 0x82: case 0x89: case 0xC2: case 0xE2: Fetch(); break;
            case 0x04: case 0x44: case 0x64: Rd(Zp()); break;
            case 0x14: case 0x34: case 0x54: case 0x74: case 0xD4: case 0xF4: Rd(ZpX()); break;
            case 0x0C: Rd(Abs()); break;
            case 0x1C: case 0x3C: case 0x5C: case 0x7C: case 0xDC: case 0xFC: Rd(AbsX()); break;

            default:
                PC = InstructionPc;
                return false;
        }

        return true;
    }

    /// <summary>Byte length of an instruction by opcode (only meaningful for opcodes <see cref="Step"/> supports).</summary>
    public static int InstructionLength(byte op)
    {
        if (op is 0x20) return 3;
        if (op is 0x00 or 0x40 or 0x60) return 1;
        int mode = op & 0x1F;
        return mode switch
        {
            0x00 or 0x02 => op >= 0x80 ? 2 : 1, // immediate (LDY/CPY/CPX/LDX, NOP #) vs implied
            0x01 or 0x03 or 0x04 or 0x05 or 0x06 or 0x07 => 2,
            0x09 or 0x0B => 2,
            0x10 or 0x11 or 0x13 or 0x14 or 0x15 or 0x16 or 0x17 => 2,
            0x08 or 0x0A or 0x18 or 0x1A => 1,
            _ => 3,
        };
    }

    private byte Fetch() => bus.Read(PC++, fetch: true);

    private byte Rd(ushort address) => bus.Read(address, fetch: false);

    private void Wr(ushort address, byte value) => bus.Write(address, value);

    private ushort Zp() => Fetch();

    private ushort ZpX() => (byte)(Fetch() + X);

    private ushort ZpY() => (byte)(Fetch() + Y);

    private ushort Abs()
    {
        byte lo = Fetch();
        byte hi = Fetch();
        return (ushort)((hi << 8) | lo);
    }

    private ushort AbsX() => (ushort)(Abs() + X);

    private ushort AbsY() => (ushort)(Abs() + Y);

    private ushort IndX()
    {
        byte zp = (byte)(Fetch() + X);
        return (ushort)(Rd(zp) | (Rd((byte)(zp + 1)) << 8));
    }

    private ushort IndY()
    {
        byte zp = Fetch();
        ushort baseAddr = (ushort)(Rd(zp) | (Rd((byte)(zp + 1)) << 8));
        return (ushort)(baseAddr + Y);
    }

    private void Push(byte value) => Wr((ushort)(0x0100 | S--), value);

    private byte Pull() => Rd((ushort)(0x0100 | ++S));

    private byte Nz(byte value)
    {
        P = (byte)((P & ~(FlagN | FlagZ)) | (value & FlagN) | (value == 0 ? FlagZ : 0));
        return value;
    }

    private void Lda(byte value) => A = Nz(value);

    private void Adc(byte value)
    {
        int sum = A + value + (P & FlagC);
        bool overflow = (~(A ^ value) & (A ^ sum) & 0x80) != 0;
        P = (byte)((P & ~(FlagC | FlagV)) | (sum > 0xFF ? FlagC : 0) | (overflow ? FlagV : 0));
        A = Nz((byte)sum);
    }

    private void Cmp(byte reg, byte value)
    {
        int diff = reg - value;
        P = (byte)((P & ~FlagC) | (diff >= 0 ? FlagC : 0));
        Nz((byte)diff);
    }

    private void Bit(byte value)
    {
        P = (byte)((P & ~(FlagN | FlagV | FlagZ)) | (value & (FlagN | FlagV)) | ((A & value) == 0 ? FlagZ : 0));
    }

    private void Rmw(ushort address, Func<byte, byte> op)
    {
        byte value = Rd(address);
        Wr(address, op(value));
    }

    private byte Asl(byte v)
    {
        P = (byte)((P & ~FlagC) | (v >> 7));
        return Nz((byte)(v << 1));
    }

    private byte Lsr(byte v)
    {
        P = (byte)((P & ~FlagC) | (v & 1));
        return Nz((byte)(v >> 1));
    }

    private byte Rol(byte v)
    {
        int carry = P & FlagC;
        P = (byte)((P & ~FlagC) | (v >> 7));
        return Nz((byte)((v << 1) | carry));
    }

    private byte Ror(byte v)
    {
        int carry = P & FlagC;
        P = (byte)((P & ~FlagC) | (v & 1));
        return Nz((byte)((v >> 1) | (carry << 7)));
    }

    private void Branch(bool taken)
    {
        sbyte offset = (sbyte)Fetch();
        if (taken)
        {
            PC = (ushort)(PC + offset);
        }
    }
}
