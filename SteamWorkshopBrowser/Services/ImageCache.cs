using System.Collections.Concurrent;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SteamWorkshopBrowser.Services;

public sealed class ImageCache : IDisposable
{
    private static readonly HttpClient Http = CreateClient();
    private readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _throttle = new(6, 6);

    public Task<ImageSource?> GetAsync(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        return _cache.GetOrAdd(url, key => new Lazy<Task<ImageSource?>>(() => LoadAsync(key))).Value;
    }

    private async Task<ImageSource?> LoadAsync(string url)
    {
        await _throttle.WaitAsync().ConfigureAwait(false);
        try
        {
            var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                return null;
            }

            return System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                using var stream = new MemoryStream(bytes);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 320;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return (ImageSource)image;
            });
        }
        catch
        {
            return null;
        }
        finally
        {
            _throttle.Release();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SteamWorkshopBrowser/1.0");
        return client;
    }

    public void Dispose()
    {
        _throttle.Dispose();
        Http.Dispose();
    }
}
