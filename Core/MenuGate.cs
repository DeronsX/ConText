namespace ConText.Core;

public enum Command { Pass, Consume, Previous, Next, Forward, Back, Commit, Cancel, Dismiss }

/// Hook-thread only. The physical key latch outlives the menu and a pause.
public sealed class MenuGate
{
    readonly HashSet<int> held = new(8);
    int repeating;
    public bool Open { get; private set; }
    public bool Held => held.Count != 0;
    public void Show() => Open = true;
    public void Close() { Open = false; repeating = 0; }
    public void Reset() { Close(); held.Clear(); }
    static int Id(int vk, bool extended) => extended && vk == 13 ? 269 : vk;
    public void BlockUntilUp(int key, bool extended = false) => held.Add(Id(key, extended));
    public Command Handle(int vk, bool down, bool extended = false, bool deferCommit = false)
    {
        int id = Id(vk, extended);
        if (!down)
        {
            if (id == repeating) repeating = 0;
            return held.Remove(id) || Open && vk is 13 or 27 or 37 or 39 or 38 or 40 or 9 ? Command.Consume : Command.Pass;
        }
        // Windows supplies typematic key-down events at the user's rate.
        // Repeat only the active navigation key in the same menu session.
        if (held.Contains(id))
        {
            if (Open && repeating == id && vk is 38 or 40)
                return vk == 38 ? Command.Previous : Command.Next;
            return Command.Consume;
        }
        if (vk == 13 && (held.Contains(13) || held.Contains(269)))
        {
            held.Add(id);
            return Command.Consume;
        }
        if (!Open) return Command.Pass;
        var cmd = vk switch
        {
            13 => Command.Commit,
            27 => Command.Cancel,
            37 => Command.Back,
            39 => Command.Forward,
            38 => Command.Previous,
            40 => Command.Next,
            9 => Command.Consume,
            16 or 17 or 18 or >= 160 and <= 165 => Command.Pass,
            _ => Command.Dismiss
        };
        if (cmd is Command.Previous or Command.Next) repeating = id;
        if (cmd is Command.Cancel or Command.Dismiss || cmd == Command.Commit && !deferCommit) Close();
        if (cmd is not (Command.Pass or Command.Dismiss)) held.Add(id);
        return cmd;
    }
}
