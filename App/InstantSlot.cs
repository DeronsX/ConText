namespace ConText;

// An immediate hit and the next physical space may race across the hook/UI threads.
// One of them takes the slot. Once a batch is committed, even a partial send cannot
// grant the space a second attempt at deleting the abbreviation.
internal sealed class InstantSlot
{
    Hit? offered;
    public void Offer(Hit hit) => Volatile.Write(ref offered, hit);
    public bool Claim(Hit hit) => ReferenceEquals(Interlocked.CompareExchange(ref offered, null, hit), hit);
    public Hit? Take() => Interlocked.Exchange(ref offered, null);
    public static Hit? WithSpace(Hit? hit) =>
        hit is { Delete: > 0 and < 256, Suffix: "", MayContinue: false, Item: { Folder: false, Trigger: Trigger.Instant } }
            ? hit with { Delete = hit.Delete + 1, Suffix = " " } : null;

    // SendInput can queue a batch while a user's space is already in the
    // keyboard queue. Make the decision in input order at our FIRST event.
    // Every event in the same batch, including key-up, gets the same decision.
    internal sealed class Packet(Hit hit, long revision, nuint tag)
    {
        internal readonly Hit Hit = hit;
        internal readonly long Revision = revision;
        internal readonly nuint Tag = tag;
        internal readonly TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    Packet? waiting;
    uint serial;
    nuint rejected;
    internal Packet Start(Hit hit, long stamp)
    {
        if (++serial == 0) ++serial;
        var packet = new Packet(hit, stamp, ((nuint)serial << 32) | Native.OwnInput);
        Volatile.Write(ref waiting, packet);
        return packet;
    }
    internal bool Suppress(nuint tag, long stamp)
    {
        if (tag == rejected) return true;
        var packet = Volatile.Read(ref waiting);
        if (packet == null || packet.Tag != tag ||
            Interlocked.CompareExchange(ref waiting, null, packet) != packet) return false;
        bool accept = packet.Revision == stamp && Claim(packet.Hit);
        if (!accept) rejected = tag;
        packet.Started.TrySetResult(accept);
        return !accept;
    }
    internal void End(Packet packet) => Interlocked.CompareExchange(ref waiting, null, packet);
}
