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
    public sealed record Ballot(int Meeting, int Move, int Forecast, int? Concern, bool? Purchases = null);
    public sealed record Meeting(int Number, int Margin);
    // Twice the quote in basis points preserves half-point changes exactly.
    public sealed record Rates(int Target, int TwiceLoan, int? Concern);

    // Selected FOMC dates in chronological order. Use the upper bound from
    // December 2008 onward. Margins are classroom assumptions, in basis points.
    private static readonly int[] Targets = [475,450,425,350,300,225,200,200,150,100,25,25,25,25];
    private static readonly int[] Margins = [225,225,250,300,325,425,400,500,575,600,575,525,450,375];

    // First, Last and ShockMeeting use calendar positions. Ballots use positions
    // within the assigned window, starting at 1. A shock lasts one meeting.
    public sealed record Rules(int First = 1, int Last = 3, int Policy = 15,
        int ShockMeeting = 0, int ShockBp = 0)
    {
        public bool Valid() =>
            First >= 1 && Last <= Targets.Length && First <= Last && Policy is 31 or 15 or 14 or 7 or 6 or 12 &&
            (ShockBp == 0 ? ShockMeeting == 0 :
                ShockBp is -50 or -25 or 25 or 50 && ShockMeeting >= First && ShockMeeting <= Last);

        public bool Allows(int move) => (Policy & (move switch
        {
            -75 => 16, -50 => 1, -25 => 2, 0 => 4, 25 => 8, _ => 0
        })) != 0;

        public bool Accepts(Ballot ballot) =>
            ballot.Meeting >= 1 && ballot.Meeting <= Last-First+1 &&
            (First + ballot.Meeting - 1 >= 12) == ballot.Purchases.HasValue &&
            Allows(ballot.Move) && ballot.Forecast is 0 or 1 or 2 &&
            (First == 1 && ballot.Meeting > 1 ? ballot.Concern is 0 or 1 or 2 : ballot.Concern is null);

        public bool CanAppend(Replay<Rates> prior, Ballot ballot) =>
            ballot.Meeting == prior.Completed + 1 && Accepts(ballot) && prior.State.Target + ballot.Move >= 25 &&
            (prior.State.Concern is null || prior.State.Concern == ballot.Concern);

        public DecisionScenario<Meeting, Ballot, Rates> Build() => Build(new Dictionary<int,int>());

        // Live events use ballot positions, relative to the assigned window.
        public bool CanShock(int meeting, int bp, int completed) =>
            meeting > completed && meeting >= 1 && meeting <= Last-First+1 &&
            First+meeting-1 != ShockMeeting && bp is -50 or -25 or 25 or 50;

        public DecisionScenario<Meeting, Ballot, Rates> Build(IReadOnlyDictionary<int,int> live)
        {
            if (!Valid() || live.Any(e => !CanShock(e.Key, e.Value, 0))) throw new ArgumentException("Invalid assignment rules.");
            // Later starts use the historical policy path through the preceding
            // meeting. Quotes are twice the simulated loan rate in basis points.
            var opening = new Rates(525,1450,null);
            for (var i=0; i<First-1; i++)
            {
                var margin = Margins[i] - (i >= 11 ? 25 : 0);
                opening = new Rates(Targets[i], opening.Target + Targets[i] + 2*margin, null);
            }
            var rounds = Enumerable.Range(First,Last-First+1).Select(n =>
                new Meeting(n-First+1, Margins[n-1] + (n == ShockMeeting ? ShockBp : live.GetValueOrDefault(n-First+1))));
            return new("2007",Last > 3 || Policy == 31 ? 2 : 1,rounds,opening,Advance);
        }

        private (Rates,int) Advance(Rates previous, Meeting round, Ballot ballot)
        {
            if (!CanAppend(new Replay<Rates>(previous,round.Number-1,null),ballot))
                throw new ArgumentException("Invalid ballot sequence.", nameof(ballot));
            var target = previous.Target + ballot.Move;
            var twiceLoan = previous.Target + target + 2 * (round.Margin - (ballot.Purchases == true ? 25 : 0));
            var correct = Math.Sign(twiceLoan - previous.TwiceLoan) + 1 == ballot.Forecast;
            return (new Rates(target,twiceLoan,ballot.Concern), correct ? 1 : 0);
        }
    }

    public static readonly DecisionScenario<Meeting, Ballot, Rates> Scenario = new Rules().Build();
    public static bool IsValid(int meeting, int? move, int? forecast, int? concern) =>
        move.HasValue && forecast.HasValue && new Rules().Accepts(new(meeting,move.Value,forecast.Value,concern));
}
