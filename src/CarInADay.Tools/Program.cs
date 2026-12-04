using CarInADay.Domain;
using CarInADay.Infrastructure;
using CarInADay.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// car-admin: the only way to create users and grant roles (SEC-03). No API endpoint grants roles.
// Uses the same database as the API (ConnectionStrings:Cars, or the default data folder).

const string Usage = """
    car-admin users provision                 create the demo users initiator-1, owner-1, approver-1 @acme.test
    car-admin users add <email> <role>        create a user (prompts for a password)
    car-admin users grant <email> <role>      add a role
    car-admin users revoke <email> <role>     remove a role
    car-admin users list                      list users and roles

    <role> is initiator, owner or approver. Passwords are typed at the prompt or read from
    the CAR_ADMIN_PASSWORD environment variable; they are never stored in the repo.
    """;

if (args.Length < 2 || args[0] != "users")
{
    Console.WriteLine(Usage);
    return 1;
}

var config = new ConfigurationBuilder()
    .AddUserSecrets(typeof(Program).Assembly, optional: true)
    .AddEnvironmentVariables()
    .Build();

var services = new ServiceCollection()
    .AddLogging()
    .AddCarData(config)
    .BuildServiceProvider();

await DataSetup.InitializeDatabaseAsync(services);
using var scope = services.CreateScope();
var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

try
{
    switch (args[1])
    {
        case "provision":
            var password = ReadPassword("Password for the three demo users: ");
            await Add(users, "initiator-1@acme.test", CarRoles.Initiator, password);
            await Add(users, "owner-1@acme.test", CarRoles.Owner, password);
            await Add(users, "approver-1@acme.test", CarRoles.Approver, password);
            break;

        case "add" when args.Length == 4:
            await Add(users, args[2], Role(args[3]), ReadPassword($"Password for {args[2]}: "));
            break;

        case "grant" when args.Length == 4:
            Check(await users.AddToRoleAsync(await Find(users, args[2]), Role(args[3])));
            Console.WriteLine($"Granted {Role(args[3])} to {args[2]}. It takes effect at their next sign-in.");
            break;

        case "revoke" when args.Length == 4:
            Check(await users.RemoveFromRoleAsync(await Find(users, args[2]), Role(args[3])));
            Console.WriteLine($"Removed {Role(args[3])} from {args[2]}. Tokens already issued stay valid until they expire.");
            break;

        case "list":
            foreach (var u in await users.Users.OrderBy(u => u.Email).ToListAsync())
                Console.WriteLine($"{u.Email,-32} {string.Join(", ", await users.GetRolesAsync(u))}");
            break;

        default:
            Console.WriteLine(Usage);
            return 1;
    }
    return 0;
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task Add(UserManager<AppUser> users, string email, string role, string password)
{
    if (!email.EndsWith("@acme.test", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Use synthetic @acme.test addresses only (SEC-06).");

    if (await users.FindByEmailAsync(email) is { } existing)
    {
        if (!await users.IsInRoleAsync(existing, role)) Check(await users.AddToRoleAsync(existing, role));
        Console.WriteLine($"{email} already exists; ensured role {role}.");
        return;
    }

    var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true };
    Check(await users.CreateAsync(user, password));
    Check(await users.AddToRoleAsync(user, role));
    Console.WriteLine($"Created {email} with role {role}.");
}

static async Task<AppUser> Find(UserManager<AppUser> users, string email) =>
    await users.FindByEmailAsync(email) ?? throw new InvalidOperationException($"No user {email}.");

static string Role(string name) => name.ToLowerInvariant() switch
{
    "initiator" or "car.initiator" => CarRoles.Initiator,
    "owner" or "car.owner" => CarRoles.Owner,
    "approver" or "car.approver" => CarRoles.Approver,
    _ => throw new InvalidOperationException($"Unknown role '{name}'. Use initiator, owner or approver."),
};

static void Check(IdentityResult result)
{
    if (!result.Succeeded)
        throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
}

static string ReadPassword(string prompt)
{
    if (Environment.GetEnvironmentVariable("CAR_ADMIN_PASSWORD") is { Length: > 0 } fromEnv) return fromEnv;

    Console.Write(prompt);
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";

    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) break;
        if (key.Key == ConsoleKey.Backspace) { if (chars.Count > 0) chars.RemoveAt(chars.Count - 1); continue; }
        chars.Add(key.KeyChar);
    }
    Console.WriteLine();
    return new string(chars.ToArray());
}
