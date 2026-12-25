using System.Collections.Immutable;

namespace QuotaBar.Domain;

public enum CaptureMode { Pull, Manual, Event }
public enum Dataset { Demo, Personal }
public enum Origin { Mock = 0, Provider = 1, Manual = 2 }

// Owner and scope are confirmed local surrogates, never login names or paths.
public sealed record PoolKey(string Service, Guid Owner, Guid Scope, string Resource)
{
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Service);
        ArgumentException.ThrowIfNullOrWhiteSpace(Resource);
        if (Owner == Guid.Empty || Scope == Guid.Empty)
            throw new ArgumentException("An unverified pool cannot receive observations.");
    }
}

public sealed record Account(Guid Id, string Alias);
public sealed record Binding(Guid Id, long Generation, Guid AccountId, string Client,
    PoolKey Pool, CaptureMode Mode, Uri? UsagePage = null);

public sealed class Catalog
{
    public ImmutableArray<Account> Accounts { get; }
    public ImmutableArray<Binding> Bindings { get; }

    public Catalog(IEnumerable<Account> accounts, IEnumerable<Binding> bindings)
    {
        Accounts = [.. accounts];
        Bindings = [.. bindings];
        var ids = new HashSet<Guid>();
        foreach (var account in Accounts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(account.Alias);
            if (account.Id == Guid.Empty || !ids.Add(account.Id))
                throw new ArgumentException("Invalid or repeated account.");
        }

        var sources = new HashSet<Guid>();
        foreach (var binding in Bindings)
        {
            binding.Pool.Validate();
            ArgumentException.ThrowIfNullOrWhiteSpace(binding.Client);
            if (!ids.Contains(binding.AccountId) || binding.Id == Guid.Empty ||
                !sources.Add(binding.Id) || binding.Generation < 1 || !Enum.IsDefined(binding.Mode))
                throw new ArgumentException("Invalid source binding.");
        }
    }

    // One read per confirmed shared pool. The first eligible binding is preferred.
    public IEnumerable<Binding> PollTargets => Bindings
        .Where(b => b.Mode == CaptureMode.Pull).DistinctBy(b => b.Pool);

    public Binding Find(Guid id) => Bindings.Single(b => b.Id == id);
}
