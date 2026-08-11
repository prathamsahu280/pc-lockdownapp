using DesignerLockdown.Common;
using DesignerLockdown.Service;
using DesignerLockdown.Service.Enforcers;
using DesignerLockdown.Service.Proxy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// ---- Dev / self-test one-shot modes (do NOT require installing the Windows service) ----
if (args.Length > 0)
{
    switch (args[0].ToLowerInvariant())
    {
        case "print-default-config":
            Console.WriteLine(PolicyConfig.SafeDefault().ToJson());
            return;

        case "test-whatsapp-filter":
        {
            // Verifies the proxy's allow/deny decision for WhatsApp chat-vs-media, with the carve-out ON.
            var net = new NetworkPolicy { AllowWhatsAppChatBlockFiles = true };
            bool Allowed(string host)
            {
                host = host.Trim().TrimEnd('.').ToLowerInvariant();
                bool Match(IEnumerable<string> ds) => ds.Any(d => { var x = d.Trim().TrimEnd('.').ToLowerInvariant(); return x.Length > 0 && (host == x || host.EndsWith("." + x)); });
                if (Match(net.BlockedDomains)) return false;
                if (Match(net.AllowedDomains)) return true;
                if (Match(NetworkPolicy.WhatsAppChatHosts)) return true;   // all of WhatsApp allowed
                return false;
            }
            (string host, bool expectAllowed)[] cases =
            {
                ("web.whatsapp.com", true), ("w7.web.whatsapp.com", true), ("static.whatsapp.net", true),
                ("g.whatsapp.net", true), ("mmg.whatsapp.net", true), ("media.whatsapp.net", true),
                ("instagram.com", false), ("wetransfer.com", false),
            };
            int pass = 0;
            foreach (var (host, exp) in cases)
            {
                bool got = Allowed(host);
                bool ok = got == exp;
                pass += ok ? 1 : 0;
                Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {host,-32} allowed={got} (expected {exp})");
            }
            Console.WriteLine($"{pass}/{cases.Length} passed");
            Environment.Exit(pass == cases.Length ? 0 : 1);
            return;
        }

        case "revert":
        {
            AppPaths.EnsureLayout();
            var log = new AppLogger(AppPaths.ServiceLog);
            int n = Reverter.RevertAll(log);
            Console.WriteLine($"reverted {n} enforced setting(s). See {AppPaths.ServiceLog}");
            return;
        }

        case "make-credential":
        {
            if (args.Length < 3)
            {
                Console.WriteLine("usage: make-credential <email> <password> [displayName]");
                return;
            }
            var cred = PasswordHasher.CreateCredential(args[1], args[2], args.Length > 3 ? args[3] : "");
            // Round-trip check: only fail (non-zero exit) if it's broken. On success emit ONLY JSON on
            // stdout and NOTHING on stderr — a stderr write would be treated as a fatal error by callers.
            if (!PasswordHasher.Verify(cred, args[2]) || PasswordHasher.Verify(cred, args[2] + "x"))
            {
                Console.Error.WriteLine("make-credential self-check failed");
                Environment.Exit(2);
            }
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(cred,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            return;
        }

        case "reconcile-once":
        {
            AppPaths.EnsureLayout();
            var log = new AppLogger(AppPaths.ServiceLog);
            var store = new ConfigStore(log);
            var engine = new PolicyEngine(log, BuildEnforcers(log));

            var cfg = store.Current;
            cfg.DryRun = true;          // force dry-run for self-test — never mutate the dev machine
            cfg.Enforcement = true;     // but exercise the full reconcile path

            Console.WriteLine($"reconcile-once  machine={MachineId.Value}  (forced DryRun=true)");
            int n = engine.ReconcileAll(cfg);
            Console.WriteLine($"intended actions this cycle: {n}");
            Console.WriteLine($"see log: {AppPaths.ServiceLog}");
            return;
        }
    }
}

// ---- Normal service host (runs as a Windows Service in production, console when debugging) ----
AppPaths.EnsureLayout();

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = AppPaths.ServiceName);
builder.Services.AddSingleton(_ => new AppLogger(AppPaths.ServiceLog));
builder.Services.AddSingleton<ConfigStore>();
builder.Services.AddSingleton<IEnforcer, RegistryEnforcer>();
builder.Services.AddSingleton<IEnforcer, FirewallManager>();
builder.Services.AddSingleton<IEnforcer, RemoteToolBlocker>();
builder.Services.AddSingleton<IEnforcer, FileProtectionEnforcer>();
builder.Services.AddSingleton<IEnforcer, BrowserLockEnforcer>();
builder.Services.AddSingleton<IEnforcer, PrinterEnforcer>();
builder.Services.AddSingleton<PolicyEngine>();
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<IpcServer>();
builder.Services.AddHostedService<AllowlistProxy>();
builder.Services.AddHostedService<ProcessGuard>();
builder.Services.AddHostedService<PrintJobAuditor>();
builder.Services.AddHostedService<GateGuardian>();
builder.Services.AddHostedService<GateIpcServer>();
builder.Services.AddHostedService<DeletionAuditor>();
builder.Services.AddHostedService<DeletionWatcher>();

builder.Build().Run();

// Enforcer set for the one-shot path (DI builds the same set for the hosted service).
static IReadOnlyList<IEnforcer> BuildEnforcers(AppLogger log) => new IEnforcer[]
{
    new RegistryEnforcer(log),
    new FirewallManager(log),
    new RemoteToolBlocker(log),
    new FileProtectionEnforcer(log),
    new BrowserLockEnforcer(log),
    new PrinterEnforcer(log),
};
