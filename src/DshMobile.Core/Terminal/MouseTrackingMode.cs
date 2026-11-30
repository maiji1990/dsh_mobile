namespace DshMobile.Core.Terminal;

/// <summary>Which mouse events the guest asked to receive (DECSET 9 / 1000 / 1002 / 1003).</summary>
public enum MouseTrackingMode
{
    /// <summary>No mouse reporting.</summary>
    None = 0,

    /// <summary>DECSET 9: press events only.</summary>
    X10 = 1,

    /// <summary>DECSET 1000: press and release.</summary>
    PressRelease = 2,

    /// <summary>DECSET 1002: press, release and motion while a button is down.</summary>
    ButtonEvent = 3,

    /// <summary>DECSET 1003: every motion event.</summary>
    AnyEvent = 4,
}
