using MediatR;
using Microsoft.Extensions.Options;
using SolaxHub.Application.Inverter.Notifications;
using SolaxHub.Domain.Inverter;
using SolaxHub.Infrastructure.Udp.Options;
using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace SolaxHub.Infrastructure.Udp.Notifications;

internal class InverterDataRefreshedUdpHandler : INotificationHandler<InverterDataRefreshed>
{
    private readonly UdpOptions _options;

    public InverterDataRefreshedUdpHandler(IOptions<UdpOptions> options)
    {
        _options = options.Value;
    }

    public async Task Handle(InverterDataRefreshed notification, CancellationToken cancellationToken)
    {
        if (_options.Enabled is false)
            return;

        foreach (var (data, port) in GenerateUdpMessages(notification.Inverter, _options.PortMapping).ToList())
        {
            using var udpSender = new UdpClient();
            udpSender.Connect(_options.Host, port);
            await udpSender.SendAsync(data, cancellationToken);
        }
    }

    private static IEnumerable<(byte[] Data, int Port)> GenerateUdpMessages(
        Inverter inverter, IReadOnlyDictionary<string, int> portMapping)
    {
        foreach (var (name, value) in GetMappableValues(inverter))
        {
            if (portMapping.TryGetValue(name, out var port))
                yield return (Encoding.UTF8.GetBytes(value), port);
        }
    }

    private static IEnumerable<(string Name, string Value)> GetMappableValues(Inverter inverter)
    {
        yield return ("BatteryCapacity", inverter.Battery.Capacity.ToString(CultureInfo.InvariantCulture));
        yield return ("BatteryPower", inverter.Battery.Power.ToString(CultureInfo.InvariantCulture));
        yield return ("InverterVoltage", inverter.InverterVoltage.ToString(CultureInfo.InvariantCulture));
        yield return ("InverterPower", inverter.InverterPower.ToString(CultureInfo.InvariantCulture));
        yield return ("FeedInPower", inverter.Grid.FeedInPower.ToString(CultureInfo.InvariantCulture));
        yield return ("ConsumeEnergy", inverter.Grid.ConsumeEnergy.ToString(CultureInfo.InvariantCulture));
        yield return ("FeedInEnergy", inverter.Grid.FeedInEnergy.ToString(CultureInfo.InvariantCulture));
        yield return ("InverterStatus", ((int)inverter.Status).ToString(CultureInfo.InvariantCulture));
        yield return ("PvPower1", inverter.Solar.Power1.ToString(CultureInfo.InvariantCulture));
        yield return ("PvVolt1", inverter.Solar.Voltage1.ToString(CultureInfo.InvariantCulture));
        yield return ("PvCurrent1", inverter.Solar.Current1.ToString(CultureInfo.InvariantCulture));
        yield return ("SolarEnergyToday", inverter.Solar.EnergyToday.ToString(CultureInfo.InvariantCulture));
        yield return ("SolarEnergyTotal", inverter.Solar.EnergyTotal.ToString(CultureInfo.InvariantCulture));
        yield return ("InverterUseMode", ((int)inverter.UseMode).ToString(CultureInfo.InvariantCulture));
        yield return ("BatteryOutputEnergyToday", inverter.Battery.OutputToday.ToString(CultureInfo.InvariantCulture));
        yield return ("BatteryInputEnergyToday", inverter.Battery.InputToday.ToString(CultureInfo.InvariantCulture));
        yield return ("BatteryOutputEnergyTotal", inverter.Battery.OutputTotal.ToString(CultureInfo.InvariantCulture));
        yield return ("BatteryInputEnergyTotal", inverter.Battery.InputTotal.ToString(CultureInfo.InvariantCulture));
        yield return ("HouseLoad", inverter.HouseLoad.ToString(CultureInfo.InvariantCulture));
        yield return ("PowerControlMode", ((int)inverter.PowerControlMode).ToString(CultureInfo.InvariantCulture));
        yield return ("LockState", ((int)inverter.LockState).ToString(CultureInfo.InvariantCulture));
    }
}
