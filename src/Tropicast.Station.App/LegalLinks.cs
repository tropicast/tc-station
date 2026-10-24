namespace Tropicast.Station.App;

/// <summary>The Terms of Service and Privacy Policy pages of the Tropicast web app the API belongs to (tc-dashboard#94).</summary>
public sealed record LegalLinks(Uri TermsOfService, Uri PrivacyPolicy)
{
    /// <summary>The Tropicast website (tropicast/tc-landing#9); <c>utm_source</c> shows the app in its analytics.</summary>
    public static Uri Website { get; } = new("https://www.tropicastradio.com/?utm_source=station-app");

    public static LegalLinks For(Uri webApp) => new(new Uri(webApp, "/terms"), new Uri(webApp, "/privacy"));
}
