using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PromptPolisher;

/// <summary>
/// 本地配置文件：%LOCALAPPDATA%/PromptPolisher/config.json。
/// 文件由 JsonSerializer 以 UTF-8（无 BOM）写出，中文不转义，可直接用记事本编辑。
/// 本类型不写入任何真实密钥；首次生成的示例文件只含占位字符串。
/// </summary>
internal sealed class AppSettings
{
    private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        // 让用户在配置文件中写入的中文保持原样，而不是被转义成 \uXXXX。
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [JsonPropertyName("Endpoint")]
    public string Endpoint { get; set; } = "http://127.0.0.1:8788/v1";

    [JsonPropertyName("ApiKey")]
    public string ApiKey { get; set; } = "YOUR_API_KEY";

    [JsonPropertyName("Model")]
    public string Model { get; set; } = "hy4flash-free";

    [JsonPropertyName("TimeoutSeconds")]
    public double TimeoutSeconds { get; set; } = 120;

    /// <summary>配置文件绝对路径：%LOCALAPPDATA%/PromptPolisher/config.json。</summary>
    public static string ConfigPath
    {
        get
        {
            string? localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                throw new InvalidOperationException("找不到 LOCALAPPDATA 环境变量，无法确定配置文件位置。");
            }

            return Path.Combine(localAppData, "PromptPolisher", "config.json");
        }
    }

    /// <summary>
    /// 读取配置文件；文件不存在时生成一份可直接用记事本编辑的中文示例配置。
    /// 示例配置只含占位密钥，不会把真实密钥或私人令牌写入代码或公开文件。
    /// </summary>
    public static AppSettings LoadOrCreate()
    {
        string path = ConfigPath;
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (!File.Exists(path))
        {
            // 字典保留插入顺序，保证示例文件字段顺序清晰；"说明" 字段在读取时会被忽略。
            var sample = new AppSettings();
            var sampleObject = new System.Collections.Generic.Dictionary<string, object?>
            {
                ["Endpoint"] = sample.Endpoint,
                ["ApiKey"] = sample.ApiKey,
                ["Model"] = sample.Model,
                ["TimeoutSeconds"] = sample.TimeoutSeconds,
                ["说明"] = "请用记事本修改本文件。Endpoint 必须是 https 地址或本机 loopback http 地址（如 http://127.0.0.1:8788/v1）；ApiKey 填自己的密钥；Model 为模型名；TimeoutSeconds 为请求超时秒数（正数）。",
            };
            string sampleJson = JsonSerializer.Serialize(sampleObject, JsonOptions) + Environment.NewLine;

            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using var writer = new StreamWriter(stream, Utf8NoBom);
                writer.Write(sampleJson);
            }
            catch (IOException) when (File.Exists(path))
            {
                // 另一个进程同时创建了配置文件：忽略本次写入，继续读取已有文件。
            }
        }

        string json = File.ReadAllText(path, Encoding.UTF8);
        AppSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("配置文件不是合法的 JSON，请用记事本检查 " + path + " 的格式。", ex);
        }

        if (settings is null)
        {
            throw new InvalidDataException("配置文件内容为空，请在 " + path + " 中填写 Endpoint、ApiKey、Model 和 TimeoutSeconds。");
        }

        settings.Validate();
        return settings;
    }

    /// <summary>校验配置；错误信息不回显 ApiKey 的值。</summary>
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Endpoint) || !Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? uri))
        {
            throw new InvalidDataException("配置项 Endpoint 必须是完整的绝对地址（https 或本机 http）。");
        }

        if (!IsAllowedEndpoint(uri))
        {
            throw new InvalidDataException("配置项 Endpoint 只允许 https 地址，或本机的 http 地址（localhost/127.0.0.1/::1）。");
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            throw new InvalidDataException("配置项 Model 不能为空，请填写模型名称。");
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new InvalidDataException("配置项 ApiKey 不能为空，请填写自己的密钥（示例文件中的 YOUR_API_KEY 仅为占位）。");
        }

        if (!double.IsFinite(TimeoutSeconds) || TimeoutSeconds <= 0 || TimeoutSeconds > 3600)
        {
            throw new InvalidDataException("配置项 TimeoutSeconds 必须是有限正数，且不超过 3600 秒。");
        }
    }

    private static bool IsAllowedEndpoint(Uri uri)
    {
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        if (uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        string host = uri.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IPAddress.TryParse(host, out IPAddress? address) && IPAddress.IsLoopback(address);
    }
}
