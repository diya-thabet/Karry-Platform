using FluentValidation;
using Karry.BuildingBlocks.Modules;
using Karry.Modules.Identity.Application;
using Karry.Modules.Identity.Infrastructure;
using Karry.SharedKernel.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Karry.Modules.Identity.Api;

/// <summary>
/// Users, invitations and deactivation (US-P1-IAM-03), roles and field levels (US-P1-IAM-05, US-P1-IAM-07). Routes
/// under <c>/api/v1/identity</c>.
/// </summary>
public sealed class IdentityModule : IModule
{
    public string Name => "identity";

    public IReadOnlyList<PermissionDefinition> Permissions => IdentityPermissions.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var connectionString = configuration.GetConnectionString("Karry");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            // Host without a database (some host tests): endpoints still map and fail only when called.
            return;
        }

        services.AddIdentityInfrastructure(configuration, connectionString);
        services.AddScoped<IValidator<InviteUser>, InviteUserValidator>();
        services.AddScoped<IValidator<CreateFieldUser>, CreateFieldUserValidator>();
        services.AddScoped<IValidator<AcceptInvitation>, AcceptInvitationValidator>();
        services.AddScoped<IValidator<ChangeUserRoles>, ChangeUserRolesValidator>();
        services.AddScoped<IValidator<CreateRole>, CreateRoleValidator>();
        services.AddScoped<IValidator<ChangeRole>, ChangeRoleValidator>();
        services.AddScoped<IValidator<ChangeFieldLevels>, ChangeFieldLevelsValidator>();
        services.AddScoped<IValidator<EnrollDevice>, EnrollDeviceValidator>();
        services.AddScoped<IValidator<UnlockOnTablet>, UnlockOnTabletValidator>();
        services.AddScoped<IValidator<StartSupportSession>, StartSupportSessionValidator>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        DeviceEndpoints.Map(endpoints);
        SupportEndpoints.Map(endpoints);
        UserEndpoints.Map(endpoints);
        RoleEndpoints.Map(endpoints);
    }
}
