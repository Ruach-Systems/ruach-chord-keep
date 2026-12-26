namespace ChordLibrary.Core;

// Only the writer's saved text pairs and counters can reach the dashboard.
// Times are Unix milliseconds. Older examples have no recorded creation time.
public sealed record LearnedExample(string Reading, string Correction, long? LearnedAt,
    long? LastUsedAt, int Uses, int Compared, int Kept);

public sealed record HandwritingReview(long At, int Groups, int OriginalMatches, int Matches,
    int Uses, int Compared, int Kept);

public sealed record HandwritingDashboard(LearnedExample[] Examples, HandwritingReview[] Reviews);
