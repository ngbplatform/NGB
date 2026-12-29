using NGB.Application.Abstractions.Services;
using NGB.Contracts.Admin;
using NGB.Core.Security;

namespace NGB.Runtime.Admin;

internal sealed class CommunicationMenuContributor : IMainMenuContributor
{
    public Task<IReadOnlyList<MainMenuGroupDto>> ContributeAsync(CancellationToken ct)
    {
        var page = new MainMenuItemDto(
            NgbResourceKinds.Page,
            NgbPermissionResources.Communications,
            "Communications",
            "/communications",
            "mail",
            65);

        return Task.FromResult<IReadOnlyList<MainMenuGroupDto>>([new("Communications", [page], 65, "mail")]);
    }
}
