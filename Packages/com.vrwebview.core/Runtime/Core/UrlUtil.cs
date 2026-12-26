using System;

namespace VrWebView
{
    public static class UrlUtil
    {
        const string SearchUrl = "https://duckduckgo.com/?q=";

        /// <summary>Turns address-bar input into an http(s) URL; anything else becomes a search.</summary>
        public static string Normalize(string input)
        {
            var text = (input ?? "").Trim();
            if (text.Length == 0) return "about:blank";
            if (text == "about:blank") return text;

            if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return uri.AbsoluteUri;

            bool looksLikeHost = text.IndexOf(' ') < 0 && !text.Contains("://") &&
                                 (text.Contains(".") || text.StartsWith("localhost"));
            if (looksLikeHost && Uri.TryCreate("https://" + text, UriKind.Absolute, out var host))
                return host.AbsoluteUri;

            return SearchUrl + Uri.EscapeDataString(text);
        }
    }
}
