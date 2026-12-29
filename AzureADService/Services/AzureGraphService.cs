using AzureADService.DTOs;
using Microsoft.Graph;

namespace AzureADService.Services
{
    public class AzureGraphService
    {
        private readonly GraphServiceClient? _client;
        private readonly Guid _tenantId;

        public AzureGraphService(GraphClientFactory factory)
            : this(factory.Client, factory.TenantId)
        {
        }

        internal AzureGraphService(GraphServiceClient? client, Guid tenantId)
        {
            _client = client;
            _tenantId = tenantId;
        }

        public bool IsConfigured => _client != null;

        public async Task<List<DirectoryUserResponse>> SearchUsersAsync(
            string query,
            CancellationToken cancellationToken)
        {
            query = query.Trim();
            if (query.Length is < 2 or > 254 || query.Any(char.IsControl))
            {
                throw new ArgumentException("Enter at least two characters of a name or work email.", nameof(query));
            }
            var prefix = query.Replace("'", "''", StringComparison.Ordinal);
            var users = await _client!.Users.GetAsync(request =>
            {
                request.QueryParameters.Select = ["id", "displayName", "mail", "userPrincipalName"];
                request.QueryParameters.Filter = $"startswith(displayName,'{prefix}') or startswith(mail,'{prefix}') or startswith(userPrincipalName,'{prefix}')";
                request.QueryParameters.Top = 20;
                request.QueryParameters.Count = true;
                request.Headers.Add("ConsistencyLevel", "eventual");
            }, cancellationToken);

            return (users?.Value ?? []).Select(ToResponse)
                .Where(user => user != null && !string.IsNullOrWhiteSpace(user.DisplayName) &&
                    !string.IsNullOrWhiteSpace(user.Email) && !string.IsNullOrWhiteSpace(user.UserPrincipalName))
                .Select(user => user!).DistinctBy(user => user.ObjectId)
                .OrderBy(user => user.DisplayName, StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        }

        public async Task<DirectoryUserResponse?> GetUserAsync(
            string identity,
            CancellationToken cancellationToken)
        {
            var user = await _client!.Users[identity].GetAsync(
                request => request.QueryParameters.Select =
                    ["id", "displayName", "mail", "userPrincipalName"],
                cancellationToken);

            return ToResponse(user);
        }

        private DirectoryUserResponse? ToResponse(Microsoft.Graph.Models.User? user)
        {
            if (!Guid.TryParse(user?.Id, out var objectId) || objectId == Guid.Empty)
            {
                return null;
            }

            return new DirectoryUserResponse(
                _tenantId,
                objectId,
                user!.DisplayName,
                string.IsNullOrWhiteSpace(user.Mail) ? user.UserPrincipalName : user.Mail,
                user.UserPrincipalName);
        }
    }
}
