namespace OpenLogix.Core.Editing;

/// <summary>
/// Bounded undo/redo history for ladder edits, scoped to a single program file. The editor
/// captures a <see cref="LadderSnapshot"/> before each edit and records it; undo/redo swap
/// snapshots between the two stacks. Editable structure only — scan state is recomputed.
/// </summary>
public sealed class LadderUndoManager
{
    private const int MaxDepth = 100;

    private readonly Stack<LadderSnapshot> _undo = new();
    private readonly Stack<LadderSnapshot> _redo = new();

    private Func<LadderSnapshot?>? _capture;
    private Action<LadderSnapshot>? _restore;

    /// <summary>Raised after the model changes through undo or redo.</summary>
    public event Action? Changed;

    /// <summary>
    /// Binds the manager to the program being edited. <c>capture</c> returns the current state
    /// (used to push the inverse direction), <c>restore</c> applies a snapshot in place.
    /// </summary>
    public void Bind(Func<LadderSnapshot?> capture, Action<LadderSnapshot> restore)
    {
        _capture = capture;
        _restore = restore;
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    /// <summary>
    /// Records a completed edit. <paramref name="before"/> is the state captured prior to the
    /// edit. A new edit invalidates the redo history, so the redo stack is cleared. Call only when
    /// the edit actually changed the model.
    /// </summary>
    public void Record(LadderSnapshot before)
    {
        Push(_undo, before);
        _redo.Clear();
        Changed?.Invoke();
    }

    public void Undo()
    {
        if (_undo.Count == 0 || _restore is null) return;
        var target = _undo.Pop();
        var current = _capture?.Invoke();
        _restore(target);
        if (current is not null) Push(_redo, current);
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0 || _restore is null) return;
        var target = _redo.Pop();
        var current = _capture?.Invoke();
        _restore(target);
        if (current is not null) Push(_undo, current);
        Changed?.Invoke();
    }

    /// <summary>Clears both stacks (new project, or the edited program file changed).</summary>
    public void Reset()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private static void Push(Stack<LadderSnapshot> stack, LadderSnapshot snapshot)
    {
        stack.Push(snapshot);
        while (stack.Count > MaxDepth && stack.Count > 1)
        {
            // Drop the oldest entry (the bottom of the stack) to bound memory.
            var items = stack.ToArray();          // items[0] = top
            stack.Clear();
            for (int i = items.Length - 1; i >= 1; i--) stack.Push(items[i]);
        }
    }
}