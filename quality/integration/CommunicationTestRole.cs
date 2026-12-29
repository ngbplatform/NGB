using Microsoft.Extensions.DependencyInjection;
using NGB.Core.Security;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Security;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.UnitOfWork;

namespace NGB.Testing.Communications;

internal sealed class CommunicationTestRole(IServiceProvider services, string subject)
{
    private readonly Guid _roleId = Guid.CreateVersion7();

    public Task<Guid> GrantAsync(params NgbPermissionKey[] permissions)
    {
        var uow = services.GetRequiredService<IUnitOfWork>();
        return uow.ExecuteInUowTransactionAsync(async ct =>
        {
            var users = services.GetRequiredService<IPlatformUserRepository>();
            var roles = services.GetRequiredService<IPlatformRoleRepository>();
            var assignments = services.GetRequiredService<IPlatformUserRoleRepository>();
            var grants = services.GetRequiredService<IPermissionSnapshotRepository>();
            var versions = services.GetRequiredService<IUserAccessVersionRepository>();
            var user = await users.UpsertAsync(subject, "communications@example.test", "Operator", true, ct);
            await roles.UpsertAsync(_roleId, "communications-test", "Communications operator", null, false, true, ct);
            await assignments.ReplaceUserRolesAsync(user, [_roleId], null, ct);
            await grants.ReplaceRolePermissionsAsync(_roleId, permissions, ct);
            await versions.IncrementAsync(user, ct);
            return user;
        });
    }
}
