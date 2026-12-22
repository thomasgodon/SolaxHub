using MediatR;
using SolaxHub.Domain.Inverter;

namespace SolaxHub.Application.Inverter.Commands.SetInverterUseModeCode;

internal sealed class SetInverterUseModeCodeCommandHandler : IRequestHandler<SetInverterUseModeCodeCommand>
{
    private readonly IInverterRepository _repository;

    public SetInverterUseModeCodeCommandHandler(IInverterRepository repository)
    {
        _repository = repository;
    }

    public async Task Handle(SetInverterUseModeCodeCommand request, CancellationToken cancellationToken)
        => await _repository.SetUseModeCodeAsync(request.Code, cancellationToken);
}
