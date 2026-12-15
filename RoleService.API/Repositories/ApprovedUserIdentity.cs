namespace RoleService.API.Repositories
{
    public sealed record ApprovedUserIdentity(
        Guid UserId,
        string Name,
        string Email,
        int RoleId,
        string Role);
}
