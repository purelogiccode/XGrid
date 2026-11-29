using System;

namespace XGrid.Cpu;

/// <summary>Direct-mapped software TLB for 4 KB pages.</summary>
internal sealed class SoftTlb
{
    private const int EntryCount = 256;

    private readonly Entry[] _entries = new Entry[EntryCount];

    /// <summary>Invalidates every TLB entry.</summary>
    public void Flush()
    {
        Array.Clear(_entries);
    }

    /// <summary>Invalidates the entry for one virtual page.</summary>
    /// <param name="virtualPageNumber">Virtual page number.</param>
    public void FlushPage(uint virtualPageNumber)
    {
        _entries[(int)(virtualPageNumber & (EntryCount - 1))].Valid = false;
    }

    /// <summary>Looks up the physical mapping for a virtual page.</summary>
    /// <param name="virtualPageNumber">Virtual page number.</param>
    /// <param name="physicalPage">Mapped physical page number.</param>
    /// <param name="writable">Whether the mapping is writable.</param>
    /// <returns><see langword="true"/> when a valid entry was found.</returns>
    public bool TryLookup(uint virtualPageNumber, out uint physicalPage, out bool writable)
    {
        Entry entry = _entries[(int)(virtualPageNumber & (EntryCount - 1))];
        if (entry.Valid && entry.VirtualPageNumber == virtualPageNumber)
        {
            physicalPage = entry.PhysicalPage;
            writable = entry.Writable;
            return true;
        }

        physicalPage = 0;
        writable = false;
        return false;
    }

    /// <summary>Inserts or replaces a virtual-to-physical page mapping.</summary>
    /// <param name="virtualPageNumber">Virtual page number.</param>
    /// <param name="physicalPage">Physical page number.</param>
    /// <param name="writable">Whether the mapping is writable.</param>
    public void Insert(uint virtualPageNumber, uint physicalPage, bool writable)
    {
        _entries[(int)(virtualPageNumber & (EntryCount - 1))] = new Entry
        {
            VirtualPageNumber = virtualPageNumber,
            PhysicalPage = physicalPage,
            Writable = writable,
            Valid = true,
        };
    }

    private struct Entry
    {
        public uint VirtualPageNumber;
        public uint PhysicalPage;
        public bool Writable;
        public bool Valid;
    }
}
