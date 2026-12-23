using System;

namespace HandViewerMod
{
    public static class ServiceAddress
    {
        public static string QueryUrl(string endpoint, string code, string region = null)
        {
            Uri uri;
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri)
                || (uri.Scheme != "http" && uri.Scheme != "https")
                || string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException("服务地址必须为 HTTP/HTTPS 地址，不能含账号信息、查询串或 fragment");
            string url = uri.AbsoluteUri.TrimEnd('/') + "/query?id=" + Uri.EscapeDataString(code ?? "");
            if (IsInternationalRegion(region))
                url += "&region=abroad";
            return url;
        }

        public static bool IsInternationalRegion(string region)
        {
            if (string.IsNullOrWhiteSpace(region)) return false;
            string normalized = region.Trim();
            return string.Equals(normalized, "abroad", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "int", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "intl", StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalized, "global", StringComparison.OrdinalIgnoreCase);
        }
    }
}
