using System;
using System.Collections.Generic;
using System.Linq;

namespace RemoteDesk
{
    public static class VirtualKey
    {
        public const ushort Back = 0x08;
        public const ushort Tab = 0x09;
        public const ushort Return = 0x0D;
        public const ushort Shift = 0x10;
        public const ushort Control = 0x11;
        public const ushort Menu = 0x12;
        public const ushort Pause = 0x13;
        public const ushort Capital = 0x14;
        public const ushort Escape = 0x1B;
        public const ushort Space = 0x20;
        public const ushort Prior = 0x21;
        public const ushort Next = 0x22;
        public const ushort End = 0x23;
        public const ushort Home = 0x24;
        public const ushort Left = 0x25;
        public const ushort Up = 0x26;
        public const ushort Right = 0x27;
        public const ushort Down = 0x28;
        public const ushort Snapshot = 0x2C;
        public const ushort Insert = 0x2D;
        public const ushort Delete = 0x2E;
        public const ushort D0 = 0x30;
        public const ushort A = 0x41;
        public const ushort C = 0x43;
        public const ushort D = 0x44;
        public const ushort E = 0x45;
        public const ushort F = 0x46;
        public const ushort I = 0x49;
        public const ushort L = 0x4C;
        public const ushort N = 0x4E;
        public const ushort P = 0x50;
        public const ushort R = 0x52;
        public const ushort S = 0x53;
        public const ushort T = 0x54;
        public const ushort V = 0x56;
        public const ushort W = 0x57;
        public const ushort X = 0x58;
        public const ushort Y = 0x59;
        public const ushort Z = 0x5A;
        public const ushort LWin = 0x5B;
        public const ushort RWin = 0x5C;
        public const ushort Apps = 0x5D;
        public const ushort NumPad0 = 0x60;
        public const ushort Multiply = 0x6A;
        public const ushort Add = 0x6B;
        public const ushort Subtract = 0x6D;
        public const ushort Decimal = 0x6E;
        public const ushort Divide = 0x6F;
        public const ushort F1 = 0x70;
        public const ushort F2 = 0x71;
        public const ushort F3 = 0x72;
        public const ushort F4 = 0x73;
        public const ushort F5 = 0x74;
        public const ushort F6 = 0x75;
        public const ushort F7 = 0x76;
        public const ushort F8 = 0x77;
        public const ushort F9 = 0x78;
        public const ushort F10 = 0x79;
        public const ushort F11 = 0x7A;
        public const ushort F12 = 0x7B;
        public const ushort NumLock = 0x90;
        public const ushort Scroll = 0x91;
        public const ushort LShift = 0xA0;
        public const ushort RShift = 0xA1;
        public const ushort LControl = 0xA2;
        public const ushort RControl = 0xA3;
        public const ushort LMenu = 0xA4;
        public const ushort RMenu = 0xA5;
        public const ushort VolumeMute = 0xAD;
        public const ushort VolumeDown = 0xAE;
        public const ushort VolumeUp = 0xAF;
        public const ushort MediaNext = 0xB0;
        public const ushort MediaPrev = 0xB1;
        public const ushort MediaStop = 0xB2;
        public const ushort MediaPlayPause = 0xB3;
        public const ushort Oem1 = 0xBA;
        public const ushort OemPlus = 0xBB;
        public const ushort OemComma = 0xBC;
        public const ushort OemMinus = 0xBD;
        public const ushort OemPeriod = 0xBE;
        public const ushort Oem2 = 0xBF;
        public const ushort Oem3 = 0xC0;
        public const ushort Oem4 = 0xDB;
        public const ushort Oem5 = 0xDC;
        public const ushort Oem6 = 0xDD;
        public const ushort Oem7 = 0xDE;

        private static readonly Dictionary<ushort, string> Names = BuildNames();
        private static readonly List<ushort> Selectable = BuildSelectable();

        private static Dictionary<ushort, string> BuildNames()
        {
            var d = new Dictionary<ushort, string>
            {
                [Back] = "Backspace",
                [Tab] = "Tab",
                [Return] = "Enter",
                [Shift] = "Shift",
                [Control] = "Ctrl",
                [Menu] = "Alt",
                [Pause] = "Pause",
                [Capital] = "CapsLock",
                [Escape] = "Esc",
                [Space] = "Space",
                [Prior] = "PgUp",
                [Next] = "PgDn",
                [End] = "End",
                [Home] = "Home",
                [Left] = "←",
                [Up] = "↑",
                [Right] = "→",
                [Down] = "↓",
                [Snapshot] = "PrtSc",
                [Insert] = "Insert",
                [Delete] = "Delete",
                [LWin] = "Win",
                [RWin] = "Win phải",
                [Apps] = "Menu",
                [Multiply] = "Num *",
                [Add] = "Num +",
                [Subtract] = "Num -",
                [Decimal] = "Num .",
                [Divide] = "Num /",
                [NumLock] = "NumLock",
                [Scroll] = "ScrollLock",
                [LShift] = "Shift",
                [RShift] = "Shift phải",
                [LControl] = "Ctrl",
                [RControl] = "Ctrl phải",
                [LMenu] = "Alt",
                [RMenu] = "AltGr",
                [VolumeMute] = "Tắt tiếng",
                [VolumeDown] = "Giảm âm",
                [VolumeUp] = "Tăng âm",
                [MediaNext] = "Bài kế",
                [MediaPrev] = "Bài trước",
                [MediaStop] = "Dừng phát",
                [MediaPlayPause] = "Phát/Dừng",
                [Oem1] = ";",
                [OemPlus] = "=",
                [OemComma] = ",",
                [OemMinus] = "-",
                [OemPeriod] = ".",
                [Oem2] = "/",
                [Oem3] = "`",
                [Oem4] = "[",
                [Oem5] = "\\",
                [Oem6] = "]",
                [Oem7] = "'"
            };
            for (int i = 0; i <= 9; i++)
            {
                d[(ushort)(D0 + i)] = i.ToString();
                d[(ushort)(NumPad0 + i)] = "Num " + i;
            }
            for (int i = 0; i < 26; i++) d[(ushort)(A + i)] = ((char)('A' + i)).ToString();
            for (int i = 0; i < 24; i++) d[(ushort)(F1 + i)] = "F" + (i + 1);
            return d;
        }

        private static List<ushort> BuildSelectable()
        {
            var list = new List<ushort>();
            for (int i = 0; i < 26; i++) list.Add((ushort)(A + i));
            for (int i = 0; i <= 9; i++) list.Add((ushort)(D0 + i));
            for (int i = 0; i < 12; i++) list.Add((ushort)(F1 + i));
            list.AddRange(new[] { Escape, Return, Tab, Space, Back, Delete, Insert, Home, End, Prior, Next, Left, Up, Right, Down, Snapshot, Pause, Apps, Capital, NumLock, Scroll });
            list.AddRange(new[] { Oem1, OemPlus, OemComma, OemMinus, OemPeriod, Oem2, Oem3, Oem4, Oem5, Oem6, Oem7 });
            for (int i = 0; i <= 9; i++) list.Add((ushort)(NumPad0 + i));
            list.AddRange(new[] { Multiply, Add, Subtract, Decimal, Divide });
            list.AddRange(new[] { VolumeMute, VolumeDown, VolumeUp, MediaPlayPause, MediaNext, MediaPrev, MediaStop });
            return list;
        }

        public static IReadOnlyList<ushort> SelectableKeys => Selectable;

        public static string Name(ushort vk) => Names.TryGetValue(vk, out var n) ? n : "0x" + vk.ToString("X2");

        public static bool IsModifier(ushort vk) =>
            vk == Shift || vk == Control || vk == Menu || vk == LWin || vk == RWin ||
            vk == LShift || vk == RShift || vk == LControl || vk == RControl || vk == LMenu || vk == RMenu;

        public static bool IsExtended(ushort vk)
        {
            if (vk >= Prior && vk <= Down) return true;
            if (vk >= 0xA6 && vk <= 0xB7) return true;
            switch (vk)
            {
                case Insert:
                case Delete:
                case Snapshot:
                case LWin:
                case RWin:
                case Apps:
                case Divide:
                case NumLock:
                case RControl:
                case RMenu:
                    return true;
            }
            return false;
        }

        public static string ComboText(IEnumerable<ushort> keys) => string.Join(" + ", (keys ?? Enumerable.Empty<ushort>()).Select(Name));

        public static readonly ushort[] CtrlAltDel = { Control, Menu, Delete };
    }
}
