using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>A controller that isn't there, for the tests: every game on this PC has its own, no driver is needed, and no window has
/// to be in front. Nothing of this runs until the control port asks for it. Then the game's Input System gets one more Xbox
/// controller, and all the rest (bindings, dead zones, the change from the keyboard) is the game's own.</summary>
internal static unsafe class Pad
{
    private const int LongestMs = 10_000;
    private static readonly string[] Buttons = ["up", "down", "left", "right", "start", "select", "l3", "r3", "lb", "rb", "", "", "a", "b", "x", "y"]; // by bit

    // InputDevice.DeviceFlags
    private const int DisabledInFrontend = 0x20, AskedIfDisabled = 0x40, DisabledInRuntime = 0x80, DisabledInBackground = 0x100,
        RunsInBackground = 0x800, AskedIfItRuns = 0x1000;

    /// <summary>XInputControllerWindowsState: what Windows says of a real one.</summary>
    private struct State
    {
        public ushort Buttons;
        public byte LeftTrigger, RightTrigger;
        public short LeftX, LeftY, RightX, RightY;
    }

    /// <summary>LowLevel.StateEvent with that in it.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct StateEvent
    {
        public uint Type;
        public ushort Size, Device;
        public double Time;
        public int Id;
        public uint Format;
        public State State;
    }

    private static nint _device, _interactor; // handles
    private static long _until; // 0: nothing is held
    private static bool _on;
    private static readonly List<nint> Silenced = []; // handles of the real ones

    private static nint _inputSystem, _gamepadClass, _interactorClass, _queue, _now, _enabled, _added;
    private static int _flagsOff, _idOff, _formatOff;

    private static void Init()
    {
        if (_added != 0) return;
        const string asm = "Unity.InputSystem", ns = "UnityEngine.InputSystem";
        _inputSystem = Il2Cpp.Class(asm, ns, "InputSystem");
        _gamepadClass = Il2Cpp.Class(asm, ns, "Gamepad");
        _interactorClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "Interactor");
        _queue = Il2Cpp.Method(_inputSystem, "QueueEvent", ns + ".LowLevel.InputEventPtr");
        _now = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.InputModule", "UnityEngineInternal.Input", "NativeInputSystem"), "get_currentTime", 0);
        var device = Il2Cpp.Class(asm, ns, "InputDevice");
        _flagsOff = Il2Cpp.FieldOffset(device, "m_DeviceFlags");
        _idOff = Il2Cpp.FieldOffset(device, "m_DeviceId");
        _formatOff = Il2Cpp.FieldOffset(device, "m_StateBlock"); // its first field
        _enabled = Il2Cpp.Method(device, "get_enabled", 0);
        _added = Il2Cpp.Method(device, "get_added", 0);
    }

    private static bool Is(nint getter, nint device) => Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(getter, device)) != 0;

    private static nint Device()
    {
        var device = Il2Cpp.Target(_device);
        if (device == 0 || !Is(_added, device))
        {
            Il2Cpp.Free(_device);
            device = Il2Cpp.Invoke(Il2Cpp.Method(_inputSystem, "AddDevice", "System.String", "System.String", "System.String"), 0,
                Il2Cpp.NewString("XInputControllerWindows"), 0, 0);
            _device = Il2Cpp.Pin(device);
            Log.Info("pad: the game has a controller from the tests");
        }
        // The Input System asks Windows whether a device works without the window in front. Windows doesn't know this one, so it
        // would be off whenever it is needed.
        ref int flags = ref *(int*)(device + _flagsOff);
        flags = flags & ~(DisabledInFrontend | DisabledInRuntime | DisabledInBackground) | AskedIfDisabled | RunsInBackground | AskedIfItRuns;
        return device;
    }

    /// <summary>A real one at this PC would play along in every game.</summary>
    private static void SilenceOthers(nint ours)
    {
        foreach (var pad in Il2Cpp.ArrayItems(Il2Cpp.StaticFieldObject(_gamepadClass, "s_Gamepads")))
        {
            if (pad == 0 || pad == ours || !Is(_enabled, pad)) continue;
            byte keepSending = 0;
            Il2Cpp.Invoke(Il2Cpp.Method(_inputSystem, "DisableDevice", 2), 0, pad, (nint)(&keepSending));
            Silenced.Add(Il2Cpp.Pin(pad));
            Log.Info("pad: a real controller is off meanwhile");
        }
    }

    private static void Send(nint device, State state)
    {
        var e = new StateEvent
        {
            Type = 0x53544154, // STAT
            Size = (ushort)sizeof(StateEvent),
            Device = (ushort)*(int*)(device + _idOff),
            Time = Il2Cpp.UnboxValue<double>(Il2Cpp.Invoke(_now, 0)),
            Format = *(uint*)(device + _formatOff),
            State = state,
        };
        var ptr = &e;
        Il2Cpp.Invoke(_queue, 0, (nint)(&ptr)); // copied: the game reads it at the start of its next frame
    }

    /// <summary>Once per frame, before the control port. Whoever pressed may be gone by now: every press ends by itself.</summary>
    public static void Tick()
    {
        if (!_on) return;
        var device = Device();
        SilenceOthers(device);
        if (_until == 0 || Environment.TickCount64 < _until) return;
        _until = 0;
        Send(device, default);
    }

    private static void Off()
    {
        if (!_on) return;
        _on = false;
        _until = 0;
        Send(Device(), default); // it stays there: without it the game would say that the controller is gone
        foreach (var handle in Silenced)
        {
            if (Il2Cpp.Target(handle) is not 0 and var pad && Is(_added, pad)) Il2Cpp.Invoke(Il2Cpp.Method(_inputSystem, "EnableDevice", 1), 0, pad);
            Il2Cpp.Free(handle);
        }
        Silenced.Clear();
    }

    /// <summary>
    /// {"cmd":"pad","left":[0,1],"right":[0.2,0],"lt":0,"rt":1,"buttons":["a"],"ms":200}: held like this from the next frame on, for that
    /// long or until the next "pad". What isn't named is let go. Up and right are positive. "on":false lets go and gives
    /// real controllers back. Answers where the player is and looks, and what the interact button would use now.
    /// </summary>
    public static bool HandleCommand(JsonElement req, Utf8JsonWriter w)
    {
        Init();
        if (req.TryGetProperty("on", out var on) && !on.GetBoolean()) { Off(); return true; }
        var state = new State { LeftTrigger = Trigger("lt"), RightTrigger = Trigger("rt") };
        (state.LeftX, state.LeftY) = Stick("left");
        (state.RightX, state.RightY) = Stick("right");
        if (req.TryGetProperty("buttons", out var buttons))
            foreach (var b in buttons.EnumerateArray())
            {
                int bit = b.GetString() is { Length: > 0 } name ? Array.IndexOf(Buttons, name) : -1;
                if (bit < 0) { w.WriteString("error", $"no button {b}: {string.Join(" ", Buttons)}"); return false; }
                state.Buttons |= (ushort)(1 << bit);
            }
        _on = true;
        var device = Device();
        SilenceOthers(device);
        Send(device, state);
        _until = Environment.TickCount64 + Math.Clamp(req.TryGetProperty("ms", out var ms) ? ms.GetInt32() : 100, 1, LongestMs);
        w.WriteBoolean("enabled", Is(_enabled, device));
        w.WriteNumber("real_ones_off", Silenced.Count);
        w.WriteString("target", Target());
        Mod.WritePlayer(w);
        return true;

        byte Trigger(string name) => req.TryGetProperty(name, out var v) ? (byte)(Math.Clamp(v.GetSingle(), 0, 1) * 255) : (byte)0;
        (short, short) Stick(string name) => req.TryGetProperty(name, out var v) ? (Axis(v[0]), Axis(v[1])) : ((short)0, (short)0);
        static short Axis(JsonElement v) => (short)(Math.Clamp(v.GetSingle(), -1, 1) * short.MaxValue);
    }

    /// <summary>The class of what the player looks at and can use, or "".</summary>
    private static string Target()
    {
        var interactor = Il2Cpp.Target(_interactor);
        if (!Unity.Alive(interactor))
        {
            Il2Cpp.Free(_interactor);
            interactor = Unity.FindAny(_interactorClass);
            _interactor = interactor != 0 ? Il2Cpp.Pin(interactor) : 0;
        }
        var target = interactor == 0 ? 0 : Il2Cpp.Invoke(Il2Cpp.Method(_interactorClass, "get_Target", 0), interactor);
        return target == 0 ? "" : Il2Cpp.ClassName(Il2Cpp.ObjectClass(target));
    }
}
