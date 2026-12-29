using SimulationPlatform.Simulations.Economics;
using Xunit;

namespace Tests.Unit;

public class DecisionScenarioTests
{
    [Fact]
    public void LiveMarginsLockAtTheClassFrontierAndExpireAfterOneMeeting()
    {
        var rules = new CreditCrisis.Rules(8, 10, 15, 10, 25);
        Assert.False(rules.CanShock(1, 25, 1));
        Assert.True(rules.CanShock(2, -50, 1));
        Assert.False(rules.CanShock(2, 45, 1));
        Assert.False(rules.CanShock(3, 25, 1));
        Assert.False(rules.CanShock(4, 25, 1));
        var live = rules.Build(new Dictionary<int,int> { [2] = -50 });
        CreditCrisis.Ballot[] votes = [new(1,0,2,null),new(2,0,2,null),new(3,0,2,null)];
        Assert.Equal(rules.Build().Play(votes.Take(1)), live.Play(votes.Take(1)));
        Assert.Equal(rules.Build().Play(votes.Take(2)).State.TwiceLoan - 100, live.Play(votes.Take(2)).State.TwiceLoan);
        Assert.Equal(rules.Build().Play(votes).State, live.Play(votes).State);
        Assert.Throws<ArgumentException>(() => rules.Build(new Dictionary<int,int> { [3] = 25 }));
    }

    [Fact]
    public void EveryPolicyPathAndForecastRetainsTheOriginalScore()
    {
        int[] moves = [-50, -25, 0, 25];
        foreach (var a in moves)
        foreach (var b in moves)
        foreach (var c in moves)
        for (int code = 0; code < 27; code++)
        {
            CreditCrisis.Ballot[] votes = [
                new(1, a, code % 3, null), new(2, b, code / 3 % 3, 0), new(3, c, code / 9, 0)];
            double[] quotes = [725, 750+a/2d, 750+a+b/2d, 775+a+b+c/2d];
            var score = Enumerable.Range(0, 3).Count(i =>
                votes[i].Forecast == 1 + Math.Sign(quotes[i+1]-quotes[i]));
            var result = CreditCrisis.Scenario.Play(votes);
            Assert.Equal(score, result.Score);
            Assert.Equal(525+a+b+c, result.State.Target);
            Assert.Equal((int)(2*quotes[3]), result.State.TwiceLoan);
        }
    }

    [Fact]
    public void IncompleteAndInvalidHistoriesCannotEarnScores()
    {
        var scenario = CreditCrisis.Scenario;
        var first = new CreditCrisis.Ballot(1, 0, 2, null);
        var second = new CreditCrisis.Ballot(2, -25, 0, 1);
        var third = second with { Meeting=3 };
        Assert.Null(scenario.Play([first,second]).Score);
        Assert.Throws<ArgumentException>(() => scenario.Play([second]));
        Assert.Throws<ArgumentException>(() => scenario.Play([first,first]));
        Assert.Throws<ArgumentException>(() => scenario.Play([first,second,third with { Concern=0 }]));
        Assert.Throws<ArgumentException>(() => scenario.Play([first,second,third,third]));
        Assert.False(CreditCrisis.IsValid(1, null, 1, null));
        Assert.False(CreditCrisis.IsValid(1, 100, 1, null));
        Assert.False(CreditCrisis.IsValid(2, 25, 4, 0));
    }

    [Fact]
    public void OtherModelsCanUseLongerTimelines()
    {
        var inventory = new DecisionScenario<int,int,int>("stock",1,[10,10,10,0,10,10,10,10],0,
            (units,delivery,sold)=>(units+delivery-sold,sold));
        var result = inventory.Play([8,8,8,6,8,8,8,8]);
        Assert.Equal(8, result.State);
        Assert.Equal(62, result.Score);
    }

    [Fact]
    public void OctoberStartAppliesTemporaryShockAndLimitsMoves()
    {
        var rules = new CreditCrisis.Rules(2,3,6,2,50);
        var scenario = rules.Build();
        var hold = new CreditCrisis.Ballot(1,0,2,null);
        Assert.Equal(475, scenario.Play([]).State.Target);
        Assert.Equal(1500, scenario.Play([hold]).State.TwiceLoan);
        var final = scenario.Play([hold,new(2,0,0,null)]);
        Assert.Equal(1450, final.State.TwiceLoan);
        Assert.Equal(2, final.Score);
        Assert.Throws<ArgumentException>(() => scenario.Play([hold with { Move = 25 }]));
        Assert.False((rules with { First=3 }).Valid());
        Assert.False((rules with { Policy=0 }).Valid());
        Assert.False((rules with { ShockBp=100 }).Valid());
    }

    [Fact]
    public void SingleMeetingDoesNotRequireARevision()
    {
        var scenario = new CreditCrisis.Rules(3,3).Build();
        var final = scenario.Play([new(1,0,2,null)]);
        Assert.Equal(1, final.Score);
        Assert.Equal(450, final.State.Target);
    }

    [Fact]
    public void HistoricalDecisionsReachTheUpperBoundAndPurchasesDoNotStack()
    {
        int[] moves = [-50,-25,-25,-75,-50,-75,-25,0,-50,-50,-75,0,0,0];
        var scenario = new CreditCrisis.Rules(1,14,31).Build();
        var votes = moves.Select((move,i) => new CreditCrisis.Ballot(i+1,move,0,
            i==0 ? null : 1, i>=11 ? true : null)).ToArray();
        Assert.Null(scenario.Play(votes.Take(13)).Score);
        var final = scenario.Play(votes);
        Assert.Equal(25,final.State.Target);
        Assert.Equal(750,final.State.TwiceLoan);
        Assert.NotNull(final.Score);
        Assert.Throws<ArgumentException>(() => scenario.Play(votes.Take(11).Append(votes[11] with { Move=-25 })));
        Assert.Throws<ArgumentException>(() => scenario.Play(votes.Take(11).Append(votes[11] with { Purchases=null })));
        Assert.Throws<ArgumentException>(() => scenario.Play([votes[0] with { Purchases=true }]));
        Assert.False(new CreditCrisis.Rules(1,15).Valid());
        for(int n=1;n<=14;n++)
        {
            var opening = new CreditCrisis.Rules(n,14,31).Build().Play([]).State;
            var prior = scenario.Play(votes.Take(n-1)).State;
            Assert.Equal(prior.Target,opening.Target);
            Assert.Equal(prior.TwiceLoan,opening.TwiceLoan);
        }
    }
}
