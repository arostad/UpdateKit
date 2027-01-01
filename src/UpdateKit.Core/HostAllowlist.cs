namespace UpdateKit;

public sealed class HostAllowlist
{
    public static readonly IReadOnlyList<string> GitHubHosts =
    [
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    ];

    private readonly HashSet<string> _hosts;

    public HostAllowlist(string? workerHost, IEnumerable<string>? extraHosts = null)
    {
        _hosts = new HashSet<string>(GitHubHosts, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(workerHost))
        {
            if (!IsHostName(workerHost))
            {
                throw new ArgumentException("The worker host is not a single host name.", nameof(workerHost));
            }

            _hosts.Add(workerHost);
        }

        if (extraHosts is not null)
        {
            foreach (var extra in extraHosts)
            {
                if (!IsHostName(extra))
                {
                    throw new ArgumentException("An extra host is not a single host name.", nameof(extraHosts));
                }

                _hosts.Add(extra);
            }
        }
    }

    public IReadOnlyCollection<string> Hosts => _hosts;

    public bool IsAllowed(Uri uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        if (uri.Port != 443)
        {
            return false;
        }

        return _hosts.Contains(uri.IdnHost);
    }

    public static bool IsHostName(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
        {
            return false;
        }

        var labels = host.Split('.');
        if (labels.Length == 0)
        {
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length is 0 or > 63)
            {
                return false;
            }

            if (label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var character in label)
            {
                if (character is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
                {
                    continue;
                }

                return false;
            }
        }

        return true;
    }
}
