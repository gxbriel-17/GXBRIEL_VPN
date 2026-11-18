namespace GXBRIEL.VPN.AcceptanceRunner;

public sealed class RunnerOptions
{
    public string Scenario { get; set; } = "all";
    public string? SubscriptionUrl { get; set; }
    public string NodeEnvVar { get; set; } = "GXBRIEL_TEST_VLESS_URI";
    public bool Verbose { get; set; }
    public string? OutputFolder { get; set; }

    public static RunnerOptions Parse(string[] args)
    {
        var options = new RunnerOptions();

        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (arg.Equals("--scenario", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.Scenario = args[++i].ToLowerInvariant();
            }
            else if (arg.Equals("--subscription", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.SubscriptionUrl = args[++i];
            }
            else if (arg.Equals("--node-env", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.NodeEnvVar = args[++i];
            }
            else if (arg.Equals("--output", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                options.OutputFolder = args[++i];
            }
            else if (arg.Equals("--verbose", StringComparison.OrdinalIgnoreCase))
            {
                options.Verbose = true;
            }
        }

        return options;
    }
}
