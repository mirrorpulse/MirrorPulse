namespace MirrorPulse.Core.Conflicts;

public sealed class ConflictChoiceBusyException() : InvalidOperationException("A different operation owns this conflict.");
