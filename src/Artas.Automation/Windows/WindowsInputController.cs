using System.Runtime.InteropServices;
using Artas.Automation.Contracts;

namespace Artas.Automation.Windows;

public sealed class WindowsInputController : IInputController
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseEventFMove = 0x0001;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const uint MouseEventFRightDown = 0x0008;
    private const uint MouseEventFRightUp = 0x0010;
    private const uint MouseEventFMiddleDown = 0x0020;
    private const uint MouseEventFMiddleUp = 0x0040;
    private const uint MouseEventFWheel = 0x0800;
    private const uint MouseEventFHwheel = 0x01000;
    private const uint KeyEventFUnicode = 0x0004;
    private const uint KeyEventFKeyUp = 0x0002;
    private const int WheelDelta = 120;

    public bool IsInputInjectionAvailable => OperatingSystem.IsWindows();

    public async Task MoveCursorAsync(int x, int y, CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        if (!SetPhysicalCursorPos(x, y))
        {
            throw new InvalidOperationException("SetCursorPos failed.");
        }

        await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        var position = await GetCursorPositionAsync(cancellationToken).ConfigureAwait(false);
        if (Math.Abs(position.X - x) > 2 || Math.Abs(position.Y - y) > 2)
        {
            throw new InvalidOperationException($"Cursor move could not be verified: expected {x},{y}; actual {position.X},{position.Y}.");
        }
    }

    public Task<CursorPosition> GetCursorPositionAsync(CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetPhysicalCursorPos(out var point)
            ? new CursorPosition(point.X, point.Y)
            : throw new InvalidOperationException("Cursor position could not be read."));
    }

    public async Task ClickAsync(CursorAction action, CancellationToken cancellationToken)
    {
        await MoveCursorAsync(action.X, action.Y, cancellationToken).ConfigureAwait(false);
        var clicks = action.DoubleClick ? 2 : 1;
        for (var index = 0; index < clicks; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MouseButton(action.Button, down: true);
            try
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                MouseButton(action.Button, down: false);
            }
            if (index + 1 < clicks)
            {
                await Task.Delay(70, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async Task DragAsync(CursorDrag drag, CancellationToken cancellationToken)
    {
        await MoveCursorAsync(drag.StartX, drag.StartY, cancellationToken).ConfigureAwait(false);
        var buttonDown = false;
        Exception? failure = null;
        try
        {
            MouseButton(drag.Button, down: true);
            buttonDown = true;
            foreach (var point in DragPath(drag.StartX, drag.StartY, drag.EndX, drag.EndY))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!SetPhysicalCursorPos(point.X, point.Y))
                {
                    throw new InvalidOperationException("Cursor drag move failed.");
                }

                await Task.Delay(12, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
        {
            failure = ex;
        }
        finally
        {
            if (buttonDown)
            {
                MouseButton(drag.Button, down: false);
            }
        }

        if (failure is not null)
        {
            throw failure;
        }
    }

    public Task ScrollAsync(int deltaX, int deltaY, CancellationToken cancellationToken)
    {
        EnsureWindows();
        cancellationToken.ThrowIfCancellationRequested();
        if (deltaY != 0)
        {
            MouseEvent(MouseEventFWheel, Math.Clamp(deltaY, -20, 20) * WheelDelta);
        }

        if (deltaX != 0)
        {
            MouseEvent(MouseEventFHwheel, Math.Clamp(deltaX, -20, 20) * WheelDelta);
        }

        return Task.CompletedTask;
    }

    public async Task TypeTextAsync(string text, CancellationToken cancellationToken)
    {
        EnsureWindows();
        for (var index = 0; index < text.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var character = text[index];
            if (char.IsHighSurrogate(character) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                UnicodeSurrogatePair(character, text[++index]);
            }
            else
            {
                UnicodeKey(character, down: true);
                UnicodeKey(character, down: false);
            }

            await Task.Delay(4, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PressKeysAsync(IReadOnlyList<string> canonicalKeys, CancellationToken cancellationToken)
    {
        EnsureWindows();
        var modifiers = canonicalKeys.Where(IsModifier).Select(VirtualKey).ToArray();
        var keys = canonicalKeys.Where(key => !IsModifier(key)).Select(VirtualKey).ToArray();
        if (keys.Length == 0)
        {
            keys = modifiers;
            modifiers = [];
        }

        var pressed = new List<ushort>();
        try
        {
            foreach (var modifier in modifiers)
            {
                VirtualKey(modifier, down: true);
                pressed.Add(modifier);
                await Task.Delay(12, cancellationToken).ConfigureAwait(false);
            }

            foreach (var key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                VirtualKey(key, down: true);
                try
                {
                    await Task.Delay(18, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    VirtualKey(key, down: false);
                }
            }
        }
        finally
        {
            for (var index = pressed.Count - 1; index >= 0; index--)
            {
                VirtualKey(pressed[index], down: false);
            }
        }
    }

    private static void MouseButton(CursorButton button, bool down)
    {
        var flag = button switch
        {
            CursorButton.Left => down ? MouseEventFLeftDown : MouseEventFLeftUp,
            CursorButton.Right => down ? MouseEventFRightDown : MouseEventFRightUp,
            CursorButton.Middle => down ? MouseEventFMiddleDown : MouseEventFMiddleUp,
            _ => throw new InvalidOperationException("Unsupported cursor button."),
        };
        MouseEvent(flag, 0);
    }

    private static void MouseEvent(uint flags, int data)
    {
        var input = new Input
        {
            Type = InputMouse,
            Data = new InputUnion { Mouse = new MouseInput { Flags = flags, MouseData = data } },
        };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
        {
            throw new InvalidOperationException("Windows mouse input injection failed.");
        }
    }

    private static void UnicodeKey(char character, bool down)
    {
        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion { Keyboard = new KeyboardInput { Scan = character, Flags = KeyEventFUnicode | (down ? 0 : KeyEventFKeyUp) } },
        };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
        {
            throw new InvalidOperationException("Windows text input injection failed.");
        }
    }

    private static void UnicodeSurrogatePair(char high, char low)
    {
        Input[] inputs =
        [
            UnicodeInput(high, down: true),
            UnicodeInput(low, down: true),
            UnicodeInput(high, down: false),
            UnicodeInput(low, down: false),
        ];
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) != inputs.Length)
        {
            throw new InvalidOperationException("Windows Unicode surrogate-pair input injection failed.");
        }
    }

    private static Input UnicodeInput(char character, bool down) =>
        new()
        {
            Type = InputKeyboard,
            Data = new InputUnion { Keyboard = new KeyboardInput { Scan = character, Flags = KeyEventFUnicode | (down ? 0 : KeyEventFKeyUp) } },
        };

    private static void VirtualKey(ushort key, bool down)
    {
        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion { Keyboard = new KeyboardInput { Vk = key, Flags = down ? 0 : KeyEventFKeyUp } },
        };
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
        {
            throw new InvalidOperationException("Windows key input injection failed.");
        }
    }

    private static bool IsModifier(string key) => key is "ctrl" or "control" or "shift" or "alt" or "win" or "cmd" or "super";

    private static ushort VirtualKey(string key) => key.ToLowerInvariant() switch
    {
        "ctrl" or "control" => 0x11,
        "shift" => 0x10,
        "alt" => 0x12,
        "win" or "cmd" or "super" => 0x5B,
        "enter" or "return" => 0x0D,
        "escape" or "esc" => 0x1B,
        "space" => 0x20,
        "tab" => 0x09,
        "backspace" => 0x08,
        "delete" => 0x2E,
        "insert" => 0x2D,
        "home" => 0x24,
        "end" => 0x23,
        "page_up" or "pageup" => 0x21,
        "page_down" or "pagedown" => 0x22,
        "plus" => 0xBB,
        "media_next" => 0xB0,
        "media_previous" => 0xB1,
        "media_stop" => 0xB2,
        "media_play_pause" => 0xB3,
        "minus" => 0xBD,
        "up" => 0x26,
        "down" => 0x28,
        "left" => 0x25,
        "right" => 0x27,
        var function when (function.Length is 2 or 3) && function[0] == 'f' && int.TryParse(function[1..], out var number) && number is >= 1 and <= 24 => (ushort)(0x6F + number),
        var single when single.Length == 1 && char.IsAsciiLetter(single[0]) => (ushort)char.ToUpperInvariant(single[0]),
        var digit when digit.Length == 1 && char.IsAsciiDigit(digit[0]) => (ushort)digit[0],
        _ => throw new InvalidOperationException($"Unsupported Windows key '{key}'."),
    };

    private static List<CursorPosition> DragPath(int startX, int startY, int endX, int endY)
    {
        var distance = Math.Max(Math.Abs(endX - startX), Math.Abs(endY - startY));
        var steps = Math.Clamp((int)Math.Ceiling(distance / 24d), 1, 24);
        var result = new List<CursorPosition>(steps);
        for (var index = 1; index <= steps; index++)
        {
            var fraction = index / (double)steps;
            result.Add(new CursorPosition(
                (int)Math.Round(startX + ((endX - startX) * fraction), MidpointRounding.AwayFromZero),
                (int)Math.Round(startY + ((endY - startY) * fraction), MidpointRounding.AwayFromZero)));
        }

        return result;
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException("Windows input injection requires Microsoft Windows.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public int MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern bool SetPhysicalCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern bool GetPhysicalCursorPos(out Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
