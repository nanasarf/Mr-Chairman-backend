namespace SimulationPlatform.Simulations.Economics;

// A partial submission can be resumed but has no final score.
public sealed record Replay<TState>(TState State, int Completed, int? Score);

public sealed class DecisionScenario<TRound, TChoice, TState>
{
    private readonly TRound[] rounds;
    private readonly TState opening;
    private readonly Func<TState, TRound, TChoice, (TState State, int Points)> advance;

    public DecisionScenario(string id, int version, IEnumerable<TRound> rounds, TState opening,
        Func<TState, TRound, TChoice, (TState State, int Points)> advance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        Id = id;
        Version = version;
        this.rounds = rounds.ToArray();
        if (this.rounds.Length == 0) throw new ArgumentException("Missing rounds.", nameof(rounds));
        this.opening = opening;
        this.advance = advance;
    }

    public string Id { get; }
    public int Version { get; }
    public int Count => rounds.Length;

    public Replay<TState> Play(IEnumerable<TChoice> decisions)
    {
        var state = opening;
        var index = 0;
        var score = 0;
        foreach (var decision in decisions)
        {
            if (index == Count) throw new ArgumentException("Too many decisions.", nameof(decisions));
            var step = advance(state, rounds[index++], decision);
            state = step.State;
            score = checked(score + step.Points);
        }
        return new Replay<TState>(state, index, index == Count ? score : null);
    }
}

public static class CreditCrisis
{
    public sealed record Ballot(int Meeting, int Move, int Forecast, int? Concern);
    public sealed record Meeting(int Number, int Margin);
    // Twice the quote in basis points preserves half-point changes exactly.
    public sealed record Rates(int Target, int TwiceLoan, int? Concern);

    public static readonly DecisionScenario<Meeting, Ballot, Rates> Scenario = new(
        "2007", 1, [new(1, 225), new(2, 225), new(3, 250)], new Rates(525, 1450, null), Advance);

    public static bool IsValid(int meeting, int? move, int? forecast, int? concern) =>
        meeting >= 1 && meeting <= Scenario.Count &&
        move is -50 or -25 or 0 or 25 && forecast is 0 or 1 or 2 &&
        (meeting == 1 ? concern is null : concern is 0 or 1 or 2);

    public static bool CanAppend(Replay<Rates> prior, Ballot ballot) =>
        ballot.Meeting == prior.Completed + 1 &&
        IsValid(ballot.Meeting, ballot.Move, ballot.Forecast, ballot.Concern) &&
        (prior.State.Concern is null || prior.State.Concern == ballot.Concern);

    private static (Rates, int) Advance(Rates previous, Meeting round, Ballot ballot)
    {
        if (!CanAppend(new Replay<Rates>(previous, round.Number - 1, null), ballot))
            throw new ArgumentException("Invalid ballot sequence.", nameof(ballot));
        var target = previous.Target + ballot.Move;
        var twiceLoan = previous.Target + target + 2 * round.Margin;
        var correct = Math.Sign(twiceLoan - previous.TwiceLoan) + 1 == ballot.Forecast;
        return (new Rates(target, twiceLoan, ballot.Concern), correct ? 1 : 0);
    }
}
