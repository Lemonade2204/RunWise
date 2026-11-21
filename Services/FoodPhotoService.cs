using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SkiaSharp;

namespace RunWise.Services;

public sealed record PhotoFood(string Name, string Portion, int? Grams, int Calories, int? Protein, string Confidence);

public sealed record PhotoResult(string Description, List<PhotoFood> Items, string? Error);

// Food photo → foods and calorie estimates, through the "food-photo" Supabase Edge Function
// (supabase/functions/food-photo). The photo is shrunk on the phone first, so it uploads quickly.
public static class FoodPhotoService
{
    private const int MaxSide = 1024;
    private const int JpegQuality = 80;

    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri(SupabaseConfig.Url + "/functions/v1/"),
        Timeout = TimeSpan.FromSeconds(60),
    };

    // Camera or gallery; null when the user cancelled
    public static async Task<FileResult?> PickAsync(bool camera)
    {
        if (camera)
        {
            if (!MediaPicker.Default.IsCaptureSupported) throw new InvalidOperationException("This phone has no camera available.");
            if (await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted)
                throw new InvalidOperationException("RunWise needs camera access to take a food photo. You can allow it in your phone's settings.");
            return await MediaPicker.Default.CapturePhotoAsync(new MediaPickerOptions { Title = "Photo of your food" });
        }
        return await MediaPicker.Default.PickPhotoAsync(new MediaPickerOptions { Title = "Choose a food photo" });
    }

    // Upright JPEG, longest side 1024 px
    public static async Task<byte[]> PrepareAsync(FileResult file)
    {
        await using var stream = await file.OpenReadAsync();
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory);
        return await Task.Run(() => Shrink(memory.ToArray()));
    }

    private static byte[] Shrink(byte[] original)
    {
        using var data = SKData.CreateCopy(original);
        using var codec = SKCodec.Create(data) ?? throw new InvalidOperationException("That file isn't a photo RunWise can read.");
        using var decoded = SKBitmap.Decode(codec) ?? throw new InvalidOperationException("That file isn't a photo RunWise can read.");
        using var upright = ApplyOrientation(decoded, codec.EncodedOrigin);

        var scale = Math.Min(1.0, MaxSide / (double)Math.Max(upright.Width, upright.Height));
        var info = new SKImageInfo(Math.Max(1, (int)(upright.Width * scale)), Math.Max(1, (int)(upright.Height * scale)));
        using var resized = upright.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) ?? upright.Copy();
        using var image = SKImage.FromBitmap(resized);
        using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, JpegQuality);
        return jpeg.ToArray();
    }

    // Phone cameras save photos sideways and note the rotation in EXIF: turn the pixels instead
    private static SKBitmap ApplyOrientation(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        int degrees = origin switch
        {
            SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.BottomRight => 180,
            SKEncodedOrigin.LeftBottom => 270,
            _ => 0,
        };
        if (degrees == 0) return bitmap.Copy();

        var swap = degrees != 180;
        var rotated = new SKBitmap(swap ? bitmap.Height : bitmap.Width, swap ? bitmap.Width : bitmap.Height);
        using var canvas = new SKCanvas(rotated);
        canvas.Translate(rotated.Width / 2f, rotated.Height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-bitmap.Width / 2f, -bitmap.Height / 2f);
        canvas.DrawBitmap(bitmap, 0, 0);
        return rotated;
    }

    public static async Task<PhotoResult> RecognizeAsync(byte[] jpeg)
    {
        if (MauiProgram.Services?.GetService(typeof(SupabaseAuthService)) is not SupabaseAuthService auth || auth.AccessToken == null)
            return new("", new(), "Please sign in again to use food photos.");

        try
        {
            var base64 = Convert.ToBase64String(jpeg);
            var response = await SendAsync(base64, auth.AccessToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && await auth.RefreshSessionAsync())
                response = await SendAsync(base64, auth.AccessToken!);

            if (response.StatusCode == HttpStatusCode.NotFound)
                return new("", new(), "Food photos aren't set up on the server yet.");
            if (!response.IsSuccessStatusCode)
            {
                System.Diagnostics.Debug.WriteLine($"Food photo failed: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return new("", new(), "Couldn't recognise the food right now. Please try again.");
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var description = root.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            var items = new List<PhotoFood>();
            if (root.TryGetProperty("items", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var i in list.EnumerateArray())
                {
                    var name = Str(i, "name");
                    var kcal = Int(i, "calories");
                    if (name.Length == 0 || kcal is not > 0) continue;
                    items.Add(new PhotoFood(name, Str(i, "portion"), Int(i, "grams"), kcal.Value, Int(i, "protein"),
                        Str(i, "confidence") is { Length: > 0 } c ? c : "medium"));
                }
            }
            return new(description, items, null);
        }
        catch (TaskCanceledException)
        {
            return new("", new(), "That took too long. Check your internet connection and try again.");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Food photo exception: {ex.Message}");
            return new("", new(), "Couldn't recognise the food right now. Check your internet connection and try again.");
        }
    }

    private static Task<HttpResponseMessage> SendAsync(string base64, string accessToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "food-photo") { Content = JsonContent.Create(new { image = base64 }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Add("apikey", SupabaseConfig.PublishableKey);
        return Http.SendAsync(request);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() ?? "" : "";

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) ? (int)Math.Round(d) : null;
}
