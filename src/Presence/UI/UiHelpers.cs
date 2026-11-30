using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;
using Presence.Core;

namespace Presence.UI;

internal static class UiHelpers
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    internal static string ActivityVerb(ActivityKind kind) => kind switch
    {
        ActivityKind.Watching => "Watching",
        ActivityKind.Listening => "Listening to",
        ActivityKind.Competing => "Competing in",
        _ => "Playing"
    };

    internal static async Task<BitmapImage?> TryLoadImageAsync(Uri uri, CancellationToken ct = default)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(uri, ct);
            if (ct.IsCancellationRequested)
            {
                return null;
            }

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
