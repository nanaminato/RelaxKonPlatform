using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace RelaxKon_Publisher.Services;

public sealed record RoleChange(string Name, string Role);
public sealed class PublisherAccess(IConfiguration config, Microsoft.Extensions.Options.IOptions<PublisherPathsOptions> paths)
{
    public sealed record Account(string Name, string Role, string TokenHash);
    private readonly object gate = new();
    private string FileName => Path.IsPathFullyQualified(paths.Value.Workspace)
        ? Path.Combine(paths.Value.Workspace, "publisher-roles.json")
        : throw new InvalidOperationException("请配置私有 Workspace 绝对路径。");
    private Dictionary<string, string> Overrides() => File.Exists(FileName)
        ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(FileName))! : [];
    private Account[] Configured => config.GetSection("PublisherUsers").Get<Account[]>() ?? [];
    public bool IsDeveloper(string name) => Configured.Any(a => a.Name == name && a.Role == "developer");
    public Account[] Accounts
    {
        get
        {
            lock (gate)
            {
                var roles = Overrides();
                return Configured.Select(a => a.Role == "admin" ? a : a with { Role = roles.GetValueOrDefault(a.TokenHash, a.Role) }).ToArray();
            }
        }
    }

    public void SetRole(string name, string role)
    {
        lock (gate)
        {
            var account = Configured.Single(a => a.Name == name);
            if (account.Role == "admin" || role is not ("viewer" or "builder" or "reviewer" or "developer" or "disabled")
                || role != "disabled" && (account.Role == "developer") != (role == "developer"))
                throw new ArgumentException("管理员仅可通过本地配置变更。");
            var roles = Overrides();
            roles[account.TokenHash] = role;
            Directory.CreateDirectory(paths.Value.Workspace);
            File.WriteAllBytes(FileName + ".tmp", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(roles));
            File.Move(FileName + ".tmp", FileName, true);
        }
    }

    public async Task Authenticate(HttpContext context, RequestDelegate next)
    {
        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : "";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var matches = Accounts.Where(a => a.TokenHash?.ToLowerInvariant() == hash).ToArray();
        if (token.Length < 32 || matches.Length != 1 || string.IsNullOrWhiteSpace(matches[0].Name)
            || matches[0].Role is not ("viewer" or "builder" or "reviewer" or "admin" or "developer")
            || Configured.Count(a => a.Name == matches[0].Name) != 1)
        {
            context.Response.StatusCode = 401;
            return;
        }
        var user = matches[0];
        if (user.Role == "developer" && context.Request.Path != "/api/publisher/session"
            && !context.Request.Path.StartsWithSegments("/api/publisher/submissions"))
        {
            context.Response.StatusCode = 403;
            return;
        }
        context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] {
            new Claim(ClaimTypes.Name, user.Name), new Claim(ClaimTypes.Role, user.Role)
        }, "Publisher"));
        context.Response.Headers.CacheControl = "no-store";
        await next(context);
    }
}

public static class Permissions
{
    public static bool Can(this ClaimsPrincipal user, string action) =>
        user.IsInRole("admin") || action switch
        {
            "build" => user.IsInRole("builder"),
            "review" => user.IsInRole("reviewer"),
            _ => false
        };
}
