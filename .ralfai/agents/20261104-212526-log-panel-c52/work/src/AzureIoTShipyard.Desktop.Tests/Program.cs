namespace AzureIoTShipyard.Desktop.Tests;

// The test apphost doubles as a deterministic Azure CLI process. No Azure account is used.
public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Take(2).SequenceEqual(new[] { "account", "show" })) return 1;
        if (args.FirstOrDefault() == "login")
        {
            Console.Error.WriteLine("DEVICE AUTH: open https://microsoft.com/devicelogin and enter TEST-CODE");
            return args.Contains("--use-device-code") ? 0 : 9;
        }
        if (args.Take(4).SequenceEqual(new[] { "iot", "dps", "enrollment-group", "list" }))
        {
            if (!args.Contains("--subscription") || !args.Contains("--dps-name") || !args.Contains("--resource-group") || !args.Contains("[].{id:enrollmentGroupId}")) return 8;
            Console.WriteLine("[{\"id\":\"group-b\"},{\"id\":\"group-a\"},{\"id\":\"group-a\"}]");
            return 0;
        }
        return 7;
    }
}
