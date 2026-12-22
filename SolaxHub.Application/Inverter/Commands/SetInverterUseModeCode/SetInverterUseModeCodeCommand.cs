using MediatR;

namespace SolaxHub.Application.Inverter.Commands.SetInverterUseModeCode;

/// <summary>
/// Sets the inverter's use mode by its register value (Gen4: 0 self use, 1 feed-in priority,
/// 2 backup, 3 manual) — the numbering the inverter reads back, unlike <c>SetInverterUseModeCommand</c>,
/// whose enum is numbered differently.
/// </summary>
public record SetInverterUseModeCodeCommand(ushort Code) : IRequest;
