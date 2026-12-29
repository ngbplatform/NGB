using NGB.Contracts.Security;
using NGB.Core.Security;
using NGB.Runtime.Security;

namespace NGB.CRM.Api.Services;

internal sealed class CrmPlatformPermissionDefinitionSource : INgbPermissionDefinitionSource
{
    public Task<IReadOnlyList<PermissionDefinitionDto>> GetDefinitionsAsync(CancellationToken ct)
    {
        const string systemGroup = "System";
        const string operationsGroup = "CRM Operations";

        IReadOnlyList<PermissionDefinitionDto> definitions =
        [
            Def(NgbSystemPermissions.UsersView, "View users", systemGroup),
            Def(NgbSystemPermissions.UsersManage, "Manage users", systemGroup),
            Def(NgbSystemPermissions.RolesView, "View roles", systemGroup),
            Def(NgbSystemPermissions.RolesManage, "Manage roles", systemGroup),
            Def(NgbSystemPermissions.PermissionsView, "View permission definitions", systemGroup),
            Def(NgbSystemPermissions.AuditView, "View audit log", systemGroup),
            Def(NgbSystemPermissions.CommunicationsView, "View communications", "Communications"),
            Def(NgbSystemPermissions.CommunicationsViewAll, "View other users' communications", "Communications"),
            Def(NgbSystemPermissions.CommunicationsViewSystem, "View system communications", "Communications"),
            Def(NgbSystemPermissions.CommunicationsResend, "Resend business communications", "Communications"),
            Def(NgbResourceKinds.System, "attachments", "read", "Read attachments", systemGroup),
            Def(NgbResourceKinds.System, "attachments", "create", "Upload attachments", systemGroup),
            Def(NgbResourceKinds.System, "attachments", "delete", "Delete attachments", systemGroup),
            Def(NgbResourceKinds.System, "notes", "read", "Read notes", systemGroup),
            Def(NgbResourceKinds.System, "notes", "create", "Create notes", systemGroup),
            Def(NgbResourceKinds.System, "notes", "update", "Update notes", systemGroup),
            Def(NgbResourceKinds.System, "notes", "delete", "Delete notes", systemGroup),
            Def(NgbResourceKinds.Page, CrmCodes.Dashboard, NgbPermissionActions.View, "View CRM dashboard", operationsGroup),
            Def(NgbResourceKinds.External, CrmCodes.Watchdog, NgbPermissionActions.View, "View CRM health", operationsGroup),
            Def(NgbResourceKinds.External, CrmCodes.BackgroundJobs, NgbPermissionActions.View, "View CRM background jobs", operationsGroup)
        ];

        return Task.FromResult(definitions);
    }

    private static PermissionDefinitionDto Def(NgbPermissionKey key, string displayName, string group)
        => new(key.ResourceKind, key.ResourceCode, key.ActionCode, displayName, group);

    private static PermissionDefinitionDto Def(
        string resourceKind,
        string resourceCode,
        string actionCode,
        string displayName,
        string group)
        => new(resourceKind, resourceCode, actionCode, displayName, group);
}
