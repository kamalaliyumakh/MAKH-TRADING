namespace MAKH.Application.Security;

public static class AuthorizationPolicies
{
    public const string PortalAccess = "PortalAccess";
    public const string PaperTrading = "PaperTrading";
    public const string FreshMfa = "FreshMfa";
    public const string RiskAdministration = "RiskAdministration";
    public const string AdministrationAccess = "Administration.Access";
    public const string AccessRequestApproval = "Administration.AccessRequests.Approve";
    public const string UserAdministration = "Administration.Users.Manage";
    public const string LiveTrading = "LiveTrading";
}
