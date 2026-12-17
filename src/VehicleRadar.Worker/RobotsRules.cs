using System.Text;
using System.Text.RegularExpressions;

namespace VehicleRadar.Worker;

public sealed class RobotsRules
{
    private const string Product = "VehicleRadar";
    private readonly Rule[] rules;

    private RobotsRules(Rule[] rules) => this.rules = rules;

    public static RobotsRules Parse(string content)
    {
        var groups = new List<Group>();
        Group? group = null;
        foreach (var row in content.Split('\n'))
        {
            var line = row.Split('#', 2)[0].Trim().TrimStart('\uFEFF');
            var separator = line.IndexOf(':');
            if (separator < 0)
            {
                continue;
            }
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (key.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (group is null || group.HasRules)
                {
                    group = new Group();
                    groups.Add(group);
                }
                group.Agents.Add(value);
            }
            else if (group is not null && (key.Equals("allow", StringComparison.OrdinalIgnoreCase) ||
                         key.Equals("disallow", StringComparison.OrdinalIgnoreCase)))
            {
                group.HasRules = true;
                if (value.StartsWith('/') && value.Length <= 2048)
                {
                    group.Rules.Add(new Rule(Canonical(value), key.Equals("allow", StringComparison.OrdinalIgnoreCase)));
                }
                else if (value.StartsWith('/'))
                {
                    throw new CollectionException("A robots.txt rule exceeds the length supported by this collector.");
                }
            }
        }

        var matching = groups.Where(group => group.Agents.Contains(Product, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (matching.Length == 0)
        {
            matching = groups.Where(group => group.Agents.Contains("*", StringComparer.OrdinalIgnoreCase)).ToArray();
        }
        var rules = matching.SelectMany(group => group.Rules).ToArray();
        if (rules.Length > 4096)
        {
            throw new CollectionException("robots.txt contains too many matching rules.");
        }
        return new RobotsRules(rules);
    }

    public bool Allows(Uri uri)
    {
        var path = Canonical(uri.PathAndQuery);
        var applicable = rules.Where(rule => rule.Matches(path))
            .OrderByDescending(rule => rule.Length)
            .ThenByDescending(rule => rule.Allow)
            .FirstOrDefault();
        return applicable?.Allow ?? true;
    }

    private static string Canonical(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '%' && index + 2 < value.Length &&
                Uri.IsHexDigit(value[index + 1]) && Uri.IsHexDigit(value[index + 2]))
            {
                var decoded = (char)((Uri.FromHex(value[index + 1]) << 4) | Uri.FromHex(value[index + 2]));
                if (char.IsAsciiLetterOrDigit(decoded) || decoded is '-' or '.' or '_' or '~')
                {
                    result.Append(decoded);
                }
                else
                {
                    result.Append('%').Append(char.ToUpperInvariant(value[index + 1]))
                        .Append(char.ToUpperInvariant(value[index + 2]));
                }
                index += 2;
            }
            else if (value[index] > 127)
            {
                var count = char.IsSurrogatePair(value, index) ? 2 : 1;
                result.Append(Uri.EscapeDataString(value.Substring(index, count)));
                index += count - 1;
            }
            else
            {
                result.Append(value[index]);
            }
        }
        return result.ToString();
    }

    private sealed class Group
    {
        public List<string> Agents { get; } = [];
        public List<Rule> Rules { get; } = [];
        public bool HasRules { get; set; }
    }

    private sealed class Rule(string path, bool allow)
    {
        private readonly Regex pattern = new(
            "^" + Regex.Escape(path.TrimEnd('$')).Replace("\\*", ".*") + (path.EndsWith('$') ? "$" : ""),
            RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);

        public bool Allow { get; } = allow;
        public int Length { get; } = path.Count(character => character is not ('*' or '$'));
        public bool Matches(string value) => pattern.IsMatch(value);
    }
}
