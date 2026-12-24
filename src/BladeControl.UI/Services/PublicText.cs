using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace BladeControl.UI.Services;

/// <summary>
/// Takes out of a text what names the person or the computer: the path of the user's folder, the
/// computer's name, and the user name in a path or in "computer\user". Everything else stays, also a
/// user name that stands alone, because it can be an ordinary word.
/// </summary>
/// <remarks>The marks have no angle brackets: a page on the web would take them for its own.</remarks>
public sealed class PublicText
{
    private const string Folder = "[user's folder]";
    private const string Computer = "[computer]";
    private const string User = "[user]";

    /// <summary>So that a computer called BLADE leaves the word BladeControl alone.</summary>
    private const string Begins = @"(?<![\p{L}\p{N}])";
    private const string Ends = @"(?![\p{L}\p{N}])";

    private readonly Regex? _private;

    /// <param name="userFolder">Its last part counts as a user name too: the two can differ.</param>
    /// <param name="computerNames">Windows shortens a long name to 15 letters, so there can be two.</param>
    public PublicText(
        string? userFolder,
        IEnumerable<string?> computerNames,
        string? domain,
        string? userName)
    {
        ArgumentNullException.ThrowIfNull(computerNames);
        string[] folder = (userFolder ?? string.Empty).Split(
            ['\\', '/'],
            StringSplitOptions.RemoveEmptyEntries);
        string? computers = AnyOf(computerNames);
        string? accounts = AnyOf([.. computerNames, domain]);
        string? users = AnyOf([userName, folder.Length > 1 ? folder[^1] : null]);

        // One pass, so that no mark is itself searched. The longest find comes first.
        var parts = new List<string>();
        if (folder.Length > 1)
        {
            string path = string.Join(@"[\\/]+", folder.Select(Regex.Escape));
            parts.Add($"(?<folder>{path}{Ends})");
        }

        if (users is not null)
        {
            if (accounts is not null)
            {
                parts.Add($@"(?<account>{Begins}{accounts}\\+{users}{Ends})");
            }

            parts.Add($@"(?<user>(?<=[\\/]){users}{Ends})");
        }

        if (computers is not null)
        {
            parts.Add($"(?<computer>{Begins}{computers}{Ends})");
        }

        _private = parts.Count == 0
            ? null
            : new Regex(
                string.Join('|', parts),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static PublicText OfThisComputer { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        [Environment.MachineName, HostName()],
        Environment.GetEnvironmentVariable("USERDOMAIN"),
        Environment.UserName);

    public string Clean(string text) => _private is null
        ? text
        : _private.Replace(text, found =>
            found.Groups["folder"].Success ? Folder
            : found.Groups["account"].Success ? $@"{Computer}\{User}"
            : found.Groups["user"].Success ? User
            : Computer);

    private static string? AnyOf(IEnumerable<string?> names)
    {
        string[] known =
        [
            .. names.OfType<string>()
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(name => name.Length)
                .Select(Regex.Escape)
        ];
        return known.Length == 0 ? null : $"(?:{string.Join('|', known)})";
    }

    private static string? HostName()
    {
        try
        {
            // Asks Windows only, not the network.
            return Dns.GetHostName();
        }
        catch (SocketException)
        {
            return null;
        }
    }
}
