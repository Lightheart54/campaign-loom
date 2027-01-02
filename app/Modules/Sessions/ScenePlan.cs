using CampaignLoom.Campaigns;

namespace CampaignLoom.Modules.Sessions;

/// <summary>One step of the plan. Most have one scene. More than one is a choice, or happens at the same time.</summary>
public class SceneStep
{
    public List<Scene> Scenes { get; init; } = [];
    public bool Together { get; set; }
}

/// <summary>
/// How a session's scenes follow each other: steps in order, and scenes that can come at any time. The file has the scenes as one list,
/// and beside it only what that can't say: which scenes share a step, and which have no place. Without those it is one scene after another,
/// which is how every session from before looks, and how an older app shows a newer one.
/// </summary>
public class ScenePlan
{
    public List<SceneStep> Steps { get; } = [];
    public List<Scene> AnyTime { get; } = [];
    public IEnumerable<Scene> All => Steps.SelectMany(x => x.Scenes).Concat(AnyTime);

    public static ScenePlan Of(Session s)
    {
        var plan = new ScenePlan();
        var names = Names(s.Scenes);
        var made = new Dictionary<SceneGroup, SceneStep>();
        foreach (var scene in s.Scenes)
        {
            var name = names[scene];
            if (s.AnyTime.Contains(name)) { plan.AnyTime.Add(scene); continue; }
            var group = s.SceneGroups.FirstOrDefault(g => g.Scenes.Contains(name));
            if (group is not null && made.TryGetValue(group, out var step)) { step.Scenes.Add(scene); continue; }
            plan.Steps.Add(step = new() { Scenes = [scene], Together = group?.Together ?? false });
            if (group is not null) made[group] = step;
        }
        return plan;
    }

    /// <summary>What each scene is called in the file: its title, with a number after it if another scene before it has the same one.</summary>
    public static Dictionary<Scene, string> Names(IEnumerable<Scene> scenes)
    {
        var names = new Dictionary<Scene, string>(ReferenceEqualityComparer.Instance);
        var taken = new HashSet<string>();
        foreach (var scene in scenes)
        {
            var name = scene.Title;
            for (var n = 2; !taken.Add(name); n++) name = $"{scene.Title} ({n})";
            names[scene] = name;
        }
        return names;
    }

    public static Scene? Find(Session s, string name) => Names(s.Scenes).FirstOrDefault(x => x.Value == name).Key;

    /// <summary>Puts this plan in the session. Once play has started, the GM stays on the scene they are on, wherever it went.</summary>
    public void SaveTo(Session s)
    {
        var now = s.Step == "prep" && s.SceneAt == 0 ? null : s.Scenes.ElementAtOrDefault(s.SceneAt);
        Steps.RemoveAll(x => x.Scenes.Count == 0);
        s.Scenes = All.ToList();
        var names = Names(s.Scenes);
        s.SceneGroups = Steps.Where(x => x.Scenes.Count > 1).Select(x => new SceneGroup { Scenes = x.Scenes.Select(y => names[y]).ToList(), Together = x.Together }).ToList();
        s.AnyTime = AnyTime.Select(x => names[x]).ToList();
        s.SceneAt = now is not null && s.Scenes.IndexOf(now) is >= 0 and var at ? at : Math.Clamp(s.SceneAt, 0, Math.Max(0, s.Scenes.Count - 1));
    }

    public int StepOf(Scene scene) => Steps.FindIndex(x => x.Scenes.Contains(scene));

    /// <summary>Gives a scene a step of its own, in front of the step that is at this place now. It can be new to the plan.</summary>
    public void PutBetween(Scene scene, int at)
    {
        // Steps left empty go only after this, so the place still means what the GM saw.
        Steps.Insert(Math.Clamp(at, 0, Steps.Count), new() { Scenes = [scene] });
        Take(scene, Steps[Math.Clamp(at, 0, Steps.Count - 1)]);
    }

    public void PutWith(Scene scene, int step)
    {
        if (Steps.ElementAtOrDefault(step) is not { } to) return;
        Take(scene, null, to);
        to.Scenes.Add(scene);
    }

    public void PutAnyTime(Scene scene)
    {
        Take(scene, null);
        AnyTime.Add(scene);
    }

    public void Remove(Scene scene) => Take(scene, null);

    /// <summary>One place earlier or later. A scene that shares a step leaves it first, and one without a place gets one.</summary>
    public void Shift(Scene scene, int by)
    {
        var at = StepOf(scene);
        if (at < 0) PutBetween(scene, by < 0 ? 0 : Steps.Count);
        else if (Steps[at].Scenes.Count > 1) PutBetween(scene, by < 0 ? at : at + 1);
        else if (at + by >= 0 && at + by < Steps.Count) PutBetween(scene, by < 0 ? at - 1 : at + 2);
    }

    /// <summary>Takes a scene out of wherever it is, except the step it was just given.</summary>
    private void Take(Scene scene, SceneStep? except, SceneStep? keep = null)
    {
        foreach (var step in Steps.Where(x => x != except)) step.Scenes.Remove(scene);
        AnyTime.Remove(scene);
        Steps.RemoveAll(x => x.Scenes.Count == 0 && x != keep);
    }
}
