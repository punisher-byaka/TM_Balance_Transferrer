using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TMApi;

internal sealed class MarketClient
{
    internal static MarketClient Default { get; } = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        BaseAddress = new Uri("https://market.csgo.com/api/v2/"),
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 64 * 1024
    });

    private readonly HttpClient client;

    internal MarketClient(HttpClient client) => this.client = client;

    internal static bool TryParseRubles(string input, out long kopecks)
    {
        kopecks = 0;
        string amount = input.Trim().Replace(',', '.');
        if (!Regex.IsMatch(amount, @"\A[0-9]+(?:\.[0-9]{1,2})?\z") ||
            !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal rubles) ||
            rubles <= 0 || rubles > long.MaxValue / 100m)
        {
            return false;
        }

        kopecks = (long)(rubles * 100);
        return true;
    }

    internal static bool ValidKey(string key) =>
        key.Length > 0 && key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    internal static string TransferPath(long kopecks, string sender, string recipient, string password, string reference) =>
        $"money-send/{kopecks.ToString(CultureInfo.InvariantCulture)}/{Uri.EscapeDataString(recipient)}" +
        $"?key={Uri.EscapeDataString(sender)}&pay_pass={Uri.EscapeDataString(password)}&custom_id={Uri.EscapeDataString(reference)}";

    internal async Task<string?> GetCurrencyAsync(string sender)
    {
        using JsonDocument? result = await ReadAsync($"get-money?key={Uri.EscapeDataString(sender)}");
        if (Success(result) == true && result!.RootElement.TryGetProperty("currency", out JsonElement currency) &&
            currency.ValueKind == JsonValueKind.String)
        {
            return currency.GetString();
        }

        return null;
    }

    internal async Task<bool?> SendAsync(long kopecks, string sender, string recipient, string password, string reference)
    {
        using JsonDocument? result = await ReadAsync(TransferPath(kopecks, sender, recipient, password, reference));
        return Success(result);
    }

    internal async Task<bool> IsTransferConfirmedAsync(string sender, string reference)
    {
        using JsonDocument? result = await ReadAsync(
            $"get-info-money-send-by-custom-id?key={Uri.EscapeDataString(sender)}&custom_id={Uri.EscapeDataString(reference)}");
        return Success(result) == true;
    }

    private static bool? Success(JsonDocument? result)
    {
        if (result?.RootElement.ValueKind == JsonValueKind.Object &&
            result.RootElement.TryGetProperty("success", out JsonElement success))
        {
            return success.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
        }

        return null;
    }

    private async Task<JsonDocument?> ReadAsync(string path)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.ConnectionClose = true;
            request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
            using HttpResponseMessage response = await client.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }
}
