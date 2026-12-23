namespace SolaxHub.Infrastructure.Mqtt.State;

/// <summary>
/// One enumeration of the MQTT interface: the inverter's register value (the <c>_code</c>) and the
/// text published for it. The texts are lower-case <c>snake_case</c> forms of Solax's own terms and
/// are a public interface; a register value without a text is published as <c>null</c>.
/// </summary>
internal sealed class MqttEnumeration
{
    private readonly (int Code, string Text)[] _values;

    public MqttEnumeration(params (int Code, string Text)[] values)
    {
        _values = values;
        Options = values.Select(v => v.Text).ToArray();
    }

    /// <summary>Every text, in register order.</summary>
    public IReadOnlyList<string> Options { get; }

    public string? TextOf(int code)
    {
        foreach (var (candidate, text) in _values)
        {
            if (candidate == code)
                return text;
        }

        return null;
    }

    public bool TryCodeOf(string? text, out int code)
    {
        foreach (var (candidate, candidateText) in _values)
        {
            if (string.Equals(candidateText, text, StringComparison.Ordinal))
            {
                code = candidate;
                return true;
            }
        }

        code = default;
        return false;
    }
}

/// <summary>The four enumerations of this hub. The codes are register values, not numbers the hub invents.</summary>
internal static class MqttEnumerations
{
    /// <summary>Input register 0x0009.</summary>
    public static readonly MqttEnumeration InverterStatus = new(
        (0, "wait"),
        (1, "check"),
        (2, "normal"),
        (3, "fault"),
        (4, "permanent_fault"),
        (5, "update"),
        (6, "eps_check"),
        (7, "eps"),
        (8, "self_test"),
        (9, "idle"),
        (10, "standby"),
        (11, "pv_wake_up_bat"),
        (12, "gen_check"),
        (13, "gen_run"));

    /// <summary>Input register 0x0054.</summary>
    public static readonly MqttEnumeration LockState = new(
        (0, "locked"),
        (1, "unlocked"),
        (2, "unlocked_advanced"));

    /// <summary>
    /// Gen4 numbering, the same for reading (holding register 0x008B) and writing (holding register
    /// 0x001F). Values 4 and 5 (peak shaving, smart schedule) have no text and are not offered:
    /// writing them is unverified and the register is EEPROM-backed.
    /// </summary>
    public static readonly MqttEnumeration UseMode = new(
        (0, "self_use"),
        (1, "feed_in_priority"),
        (2, "backup"),
        (3, "manual"));

    /// <summary>
    /// Input register 0x0100. Only the modes whose parameters the hub writes are offered; modes
    /// 2, 3, 4, 8, 9 and 11 have no text. Mode 12 (max output) is left out until it has been
    /// checked on a real inverter: adding an option later breaks nothing, removing one does.
    /// </summary>
    public static readonly MqttEnumeration PowerControlMode = new(
        (0, "disabled"),
        (1, "power_control"),
        (5, "push_power_zero"),
        (6, "self_consume_charge_discharge"),
        (7, "self_consume_charge_only"));
}
