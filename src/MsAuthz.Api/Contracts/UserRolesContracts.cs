namespace MsAuthz.Api.Contracts;

/// <summary>PUT /users/{id}/roles body. An explicit empty list removes every role; omitting it is a 400.</summary>
public class SetUserRolesRequest
{
    public required List<string> RoleCodes { get; set; }
}
