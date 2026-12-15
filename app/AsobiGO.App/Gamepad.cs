using System.Runtime.InteropServices;

namespace AsobiGO;

/* Los 16 bits bajos son los de XInput; los gatillos y el stick izquierdo se tratan como botones. */
[Flags]
enum PadButton : uint
{
    None = 0,
    DpadUp = 0x1, DpadDown = 0x2, DpadLeft = 0x4, DpadRight = 0x8,
    Menu = 0x10, View = 0x20, LS = 0x40, RS = 0x80, LB = 0x100, RB = 0x200,
    A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
    LT = 0x10000, RT = 0x20000,
    StickUp = 0x40000, StickDown = 0x80000, StickLeft = 0x100000, StickRight = 0x200000,
}

/* Mando de Xbox (XInput): el primero conectado. */
static class Gamepad
{
    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LX, LY, RX, RY;
    }

    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint user, out State state);

    const short Dead = 12000;

    public static PadButton Pressed()
    {
        for (uint i = 0; i < 4; ++i)
        {
            if (XInputGetState(i, out var s) != 0) continue;
            var p = (PadButton)s.Buttons;
            if (s.LeftTrigger > 100) p |= PadButton.LT;
            if (s.RightTrigger > 100) p |= PadButton.RT;
            if (s.LY > Dead) p |= PadButton.StickUp;
            if (s.LY < -Dead) p |= PadButton.StickDown;
            if (s.LX < -Dead) p |= PadButton.StickLeft;
            if (s.LX > Dead) p |= PadButton.StickRight;
            return p;
        }
        return PadButton.None;
    }
}