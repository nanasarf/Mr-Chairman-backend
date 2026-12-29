using SimulationPlatform.Simulations.Economics;
using Xunit;

namespace Tests.Unit;

public class DecisionScenarioTests
{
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
}
