using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;

namespace NutanixMcp.Core.Retrieval;

/// <summary>
/// Annotates Nutanix-specific acronyms on first occurrence for higher semantic and lexical recall.
/// </summary>
public static partial class QueryExpander
{
    private static readonly FrozenDictionary<string, string> Synonyms =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AHV"] = "Acropolis Hypervisor",
            ["AOS"] = "Acropolis Operating System",
            ["NDB"] = "Nutanix Database Service",
            ["NCM"] = "Nutanix Cloud Manager",
            ["NKE"] = "Nutanix Kubernetes Engine",
            ["NKP"] = "Nutanix Kubernetes Platform",
            ["NCC"] = "Nutanix Cluster Check",
            ["NUS"] = "Nutanix Unified Storage",
            ["LCM"] = "Life Cycle Manager",
            ["CVM"] = "Controller Virtual Machine",
            ["IPMI"] = "Intelligent Platform Management Interface",
            ["SSP"] = "Self Service Portal",
            ["PE"] = "Prism Element",
            ["PC"] = "Prism Central",
            ["DSF"] = "Distributed Storage Fabric",
            ["RF"] = "Replication Factor",
            ["DR"] = "Disaster Recovery",
            ["CAC"] = "Cluster-Aware Configuration",
            ["LB"] = "Load Balancer",
            ["VPC"] = "Virtual Private Cloud",
            ["KMS"] = "Key Management Server",
            ["SED"] = "Self-Encrypting Drive",
            ["UVM"] = "User Virtual Machine",
            ["IPAM"] = "IP Address Management",
            ["NIC"] = "Network Interface Card",
            ["RDMA"] = "Remote Direct Memory Access",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b[\w][\w\-]*\b", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex WordRegex();

    public static string Expand(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        StringBuilder sb = new(query.Length + 32);
        int lastIndex = 0;

        foreach (Match m in WordRegex().Matches(query))
        {
            if (m.Index > lastIndex)
            {
                sb.Append(query, lastIndex, m.Index - lastIndex);
            }

            string token = m.Value;
            sb.Append(token);

            if (Synonyms.TryGetValue(token, out string? expansion) && seen.Add(token))
            {
                sb.Append(" (").Append(expansion).Append(')');
            }

            lastIndex = m.Index + m.Length;
        }

        if (lastIndex < query.Length)
        {
            sb.Append(query, lastIndex, query.Length - lastIndex);
        }

        return sb.ToString();
    }
}
