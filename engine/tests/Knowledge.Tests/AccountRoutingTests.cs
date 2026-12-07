using System.Text.Json.Nodes;
using Knowledge.Connectors;

namespace Knowledge.Tests;

public class AccountRoutingTests
{
    static readonly Guid A=Guid.NewGuid(), B=Guid.NewGuid();
    static JsonObject Json(string text) => JsonNode.Parse(text)!.AsObject();
    static readonly ModelOffer Offer = new(new[]
    {
        Instance("home","shared","large","small"), Instance("office","shared","large","small"),
        Instance("other","different","second","small"), Instance("new-account","shared","large")
    });
    static OfferedInstance Instance(string id,string driver,params string[] models) => new(id,driver,[],true,
        models.Select(m => new OfferedModel(m,m,[new OfferedOption("reasoningEffort",["low","xhigh"],false,"low")])).ToArray(),id);
    static readonly JsonObject Routing = Json("""
        {"defaultPool":"ordinary","pools":{"ordinary":[{"instance":"home","model":"large"},{"instance":"other","model":"second","reserve":true}],
        "secondary":[{"instance":"other","model":"second"}]},"orchestrator":{"source":"pool:secondary","mode":"auto"}}
        """);
    static JsonObject Role(string source,string mode,string? model=null,string? effort=null)
    {
        var row=new JsonObject { ["source"]=source,["mode"]=mode };
        if (model is not null) row["model"]=model;
        if (effort is not null) row["effort"]=effort;
        return row;
    }
    static Pool Global() => new Pool([new("old-office","office","shared","large",PinOnly:true)],null,[],false,"rev")
    {
        Routing=Routing.DeepClone().AsObject(), ProjectRules=new JsonObject
        {
            [A.ToString()]=new JsonObject { ["leadRoute"]=Role("account:office","fixed","large","xhigh"), ["workerRoute"]=Role("account:office","auto") },
            [B.ToString()]=new JsonObject { ["leadRoute"]=Role("default","auto"), ["workerRoute"]=Role("pool:secondary","fixed","second") },
        }
    };
    static readonly DateTimeOffset Now=DateTimeOffset.UtcNow;
    static ModelLimit Out(string id,string model="*") => new(id,model,null,Now.AddHours(1),"owner",0,"owner");
    static PoolPick Pick(Pool pool,Guid? project,string role,params ModelLimit[] limits) =>
        ModelPool.Pick(AccountRouting.Scope(pool,Offer,project,role),Offer,limits,role,null,Now);

    [Fact] public void Roles_support_independent_account_boundaries_fixed_models_and_bootstrap_without_a_thread()
    {
        var pool=Global();
        Assert.Equal(("office","large"), (Pick(pool,A,"lead").Target!.Instance,Pick(pool,A,"lead").Target!.Model));
        Assert.Equal("office",Pick(pool,A,"worker").Target!.Instance);
        Assert.Equal("home",Pick(pool,B,"lead").Target!.Instance);
        Assert.Equal("other",Pick(pool,B,"worker").Target!.Instance);
        Assert.Equal("other",Pick(pool,null,"orchestrator").Target!.Instance);
        Assert.Null(Pick(pool,A,"lead",Out("office","large")).Target);
        Assert.Null(Pick(pool,B,"lead",Out("home"),Out("other")).Target);
        Assert.Null(Pick(pool,B,"worker",Out("other","second")).Target);
        Assert.Equal("other",Pick(pool,B,"lead",Out("home")).Target!.Instance);
        Assert.Null(ModelPool.Pick(AccountRouting.Scope(pool, ModelOffer.Unknown, A,"lead"), ModelOffer.Unknown,[],"lead",null,Now).Target);
        foreach (var require in new[] {true,false})
        {
            var narrowed=AccountRouting.Scope(pool,Offer,B,"lead",new Pin("old-office",null,require));
            Assert.Empty(narrowed.Targets);
            Assert.Contains("conflicts",narrowed.WaitReason);
        }
        var remapped = pool with { ForeignRules = new JsonObject { [B.ToString()] = Json("""{"lead":true,"worker":false}""") } };
        Assert.Null(Pick(remapped,B,"lead").Target);
        Assert.Contains("another T3",Pick(remapped,B,"lead").Reason);
        Assert.NotNull(Pick(remapped,B,"worker").Target);
        pool.Routing!["pools"]!["ordinary"] = new JsonArray();
        Assert.Null(Pick(pool,B,"lead").Target);
    }

    [Fact] public void Choosers_cannot_escape_accounts_order_capacity_or_fixed_models_and_prefer_returns()
    {
        var pool=Global();
        JsonObject Choice(string account,string model,string? effort=null)
        {
            var c = new JsonObject {["instance"]=account,["model"]=model,["reason"]="A short review needs less effort."};
            if (effort is not null) c["effort"]=effort;
            return c;
        }
        var selected=AccountRouting.Choose(pool,Offer,A,"worker",null,Choice("office","small"),[],Now);
        Assert.Equal(("office","small","xhigh"),(selected.Instance,selected.Model,selected.Effort));
        Assert.Equal("low",AccountRouting.Choose(pool,Offer,A,"worker",null,Choice("office","small","low"),[],Now).Effort);
        foreach (var invalid in new[]{Choice("home","small"),Choice("office","unknown"),Choice("office","small","unknown")})
            Assert.Throws<ConnectorRefused>(()=>AccountRouting.Choose(pool,Offer,A,"worker",null,invalid,[],Now));
        Assert.Throws<ConnectorRefused>(()=>AccountRouting.Choose(pool,Offer,A,"lead",null,Choice("office","large"),[],Now));
        Assert.Throws<ConnectorRefused>(()=>AccountRouting.Choose(pool,Offer,B,"lead",null,Choice("other","second"),[],Now));
        Assert.Equal("other",AccountRouting.Choose(pool,Offer,B,"lead",null,Choice("other","second"),[Out("home")],Now).Instance);
        pool.ProjectRules![B.ToString()]!["leadRoute"]=Role("default","prefer","small");
        Assert.Equal("small",Pick(pool,B,"lead").Target!.Model);
        Assert.Equal("large",Pick(pool,B,"lead",Out("home","small")).Target!.Model);
        Assert.Equal("small",Pick(pool,B,"lead").Target!.Model);
        var scoped=AccountRouting.Scope(pool,Offer,A,"lead");
        var target=Assert.Single(scoped.Targets);
        Assert.False(AccountRouting.Configured(target,Offer,null));
        var defaultEffort = target with { Effort="low" };
        Assert.False(AccountRouting.Configured(defaultEffort,Offer,Json("""{"instanceId":"office","model":"large"}""")));
        Assert.True(AccountRouting.Configured(defaultEffort,Offer,Json("""{"instanceId":"office","model":"large","options":[]}""")));
        Assert.False(AccountRouting.Configured(target,Offer,Json("""{"instanceId":"office","model":"large","options":[]}""")));
        Assert.True(AccountRouting.Configured(target,Offer,Json("""{"instanceId":"office","model":"large","options":[{"id":"reasoningEffort","value":"xhigh"}]}""")));
    }
}
