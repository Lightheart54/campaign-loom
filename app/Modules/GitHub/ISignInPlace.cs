namespace CampaignLoom.Modules.GitHub;

/// <summary>Where the sign-in to GitHub is kept between visits. There is only one.</summary>
public interface ISignInPlace
{
    /// <summary>Null if there is none, or if it can't be read.</summary>
    string? Read();
    void Write(string text);
    void Clear();
    /// <summary>A new sign-in was saved, so what an earlier version left somewhere else can go.</summary>
    void Tidy() { }
}
