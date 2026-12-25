using System;
using System.Collections.Generic;
using System.Linq;
using OpenLogix.Core.Addressing;

namespace OpenLogix.Core;

/// <summary>One symbol entry: a validated address plus a free-text description.</summary>
public sealed class SymbolEntry
{
    public required string Address { get; init; }   // canonical text, e.g. "N7:2"
    public required string Description { get; set; }
}

/// <summary>
/// The project's symbol / description database: maps plain word or bit addresses to
/// descriptions (the RSLogix data-table "Description" idea). Addresses are canonicalised
/// through <see cref="Address"/> so "N7:2" and " n7:2 " compare equal. Bit addresses keep
/// their "/bit" suffix; indexed/indirect forms are accepted as canonical text but the store
/// only guarantees the parse, not the runtime resolution.
/// </summary>
public sealed class SymbolStore
{
    private readonly List<SymbolEntry> _entries = new();

    /// <summary>All entries, in insertion order.</summary>
    public IReadOnlyList<SymbolEntry> Entries => _entries;

    /// <summary>Raised after any add/update/remove so editors and monitors can refresh.</summary>
    public event EventHandler? Changed;

    /// <summary>The description for <paramref name="address"/>, or null when undefined.</summary>
    public string? Describe(string address)
    {
        if (!TryCanonical(address, out var canonical)) return null;
        return _entries.FirstOrDefault(e => e.Address == canonical)?.Description;
    }

    /// <summary>
    /// Adds or updates the description for <paramref name="address"/>. Returns false when the
    /// address does not parse; empty descriptions delete the entry.
    /// </summary>
    public bool Set(string address, string description)
    {
        if (!TryCanonical(address, out var canonical)) return false;
        var existing = _entries.FirstOrDefault(e => e.Address == canonical);
        if (string.IsNullOrWhiteSpace(description))
        {
            if (existing is null) return true;   // nothing to delete
            _entries.Remove(existing);
        }
        else if (existing is null)
            _entries.Add(new SymbolEntry { Address = canonical, Description = description.Trim() });
        else
            existing.Description = description.Trim();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Removes the entry for <paramref name="address"/>; true when it existed.</summary>
    public bool Remove(string address)
    {
        if (!TryCanonical(address, out var canonical)) return false;
        int removed = _entries.RemoveAll(e => e.Address == canonical);
        if (removed > 0) Changed?.Invoke(this, EventArgs.Empty);
        return removed > 0;
    }

    /// <summary>Replaces all entries (project load).</summary>
    public void Load(IEnumerable<SymbolEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static bool TryCanonical(string address, out string canonical)
    {
        canonical = "";
        if (string.IsNullOrWhiteSpace(address)) return false;
        if (!Address.TryParse(address.Trim(), out var a)) return false;
        canonical = a.ToString();
        return true;
    }
}