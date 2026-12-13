using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Scm4394.Clients;

internal static class Program
{
    private const string SoapNamespace = "http://scm4394.training.local/soap/availability";
    private const string DefaultIssuer = "scm-4394-auth";
    private const string DefaultAudience = "scm-4394-api";

    public static async Task<int> Main(string[] args)
    {
        var mode = args.Length > 0 ? args[0].Trim().ToLowerInvariant() : "all";
        var baseUrl = (Environment.GetEnvironmentVariable("SERVICE_A_URL") ?? "http://localhost:8000").TrimEnd('/');
        var signingKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY");
        var issuer = Environment.GetEnvironmentVariable("JWT_ISSUER") ?? DefaultIssuer;
        var audience = Environment.GetEnvironmentVariable("JWT_AUDIENCE") ?? DefaultAudience;

        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
        {
            Console.Error.WriteLine(
                "ERROR: Set JWT_SIGNING_KEY (at least 32 characters) in the environment before running the client.");
            return 1;
        }

        if (mode == "token")
        {
            var role = args.Length > 1 ? args[1] : "user";
            var subject = args.Length > 2 ? args[2] : (role == "admin" ? "dummy-admin" : "dummy-student");
            Console.WriteLine(CreateJwt(signingKey, subject, role, issuer, audience, TimeSpan.FromHours(1)));
            return 0;
        }

        using var http = new HttpClient { BaseAddress = new Uri(baseUrl + "/") };
        var adminToken = CreateJwt(signingKey, "dummy-admin", "admin", issuer, audience, TimeSpan.FromHours(1));
        var userToken = CreateJwt(signingKey, "dummy-student", "user", issuer, audience, TimeSpan.FromHours(1));

        // Ensure clean initial seed state when running demonstrations.
        await ResetStateAsync(http, adminToken);

        switch (mode)
        {
            case "soap":
                await RunSoapDemoAsync(http, adminToken);
                break;
            case "ws":
                await RunWebSocketDemoAsync(baseUrl, http, adminToken, userToken);
                break;
            case "security":
                await RunSecurityDemoAsync(baseUrl, http, signingKey, issuer, audience, userToken, adminToken);
                break;
            case "all":
                await RunSecurityDemoAsync(baseUrl, http, signingKey, issuer, audience, userToken, adminToken);
                await ResetStateAsync(http, adminToken);
                await RunSoapDemoAsync(http, adminToken);
                await ResetStateAsync(http, adminToken);
                await RunWebSocketDemoAsync(baseUrl, http, adminToken, userToken);
                break;
            default:
                Console.Error.WriteLine("Usage: dotnet run --project clients/Scm4394.Clients -- [all|soap|ws|security|token <role> [sub]]");
                return 1;
        }

        return 0;
    }

    private static async Task ResetStateAsync(HttpClient http, string adminToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "api/reset");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var resp = await http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
    }

    private static async Task RunSoapDemoAsync(HttpClient http, string adminToken)
    {
        Console.WriteLine("\n=== TASK 3: SOAP 1.1 & WSDL DEMONSTRATION ===");

        var wsdlResp = await http.GetAsync("soap/availability?wsdl");
        Console.WriteLine($"GET /soap/availability?wsdl -> {(int)wsdlResp.StatusCode} {wsdlResp.StatusCode}");
        var wsdl = await wsdlResp.Content.ReadAsStringAsync();
        Console.WriteLine($"WSDL length: {wsdl.Length} chars (contains GetCourseAvailability: {wsdl.Contains("GetCourseAvailability")})");

        // 1. Perform a REST transaction to reserve 4 seats on 4394-R1
        var createPayload = new { team_id = "soap-demo-team", course_id = "4394-R1", seats = 4 };
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "api/enrolments")
        {
            Content = JsonContent(createPayload)
        };
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var createResp = await http.SendAsync(createReq);
        createResp.EnsureSuccessStatusCode();
        Console.WriteLine($"REST POST /api/enrolments -> {(int)createResp.StatusCode}: {await createResp.Content.ReadAsStringAsync()}");

        // 2. Call SOAP GetCourseAvailability for 4394-R1 and show XML reflecting the REST transaction
        var (validStatus, validXml) = await CallSoapGetAvailabilityAsync(http, "4394-R1");
        Console.WriteLine($"\nSOAP GetCourseAvailability('4394-R1') -> HTTP {(int)validStatus}");
        Console.WriteLine(FormatXml(validXml));

        // 3. Call SOAP GetCourseAvailability for invalid resource ID and show SOAP Fault
        var (faultStatus, faultXml) = await CallSoapGetAvailabilityAsync(http, "4394-INVALID");
        Console.WriteLine($"\nSOAP GetCourseAvailability('4394-INVALID') -> HTTP {(int)faultStatus}");
        Console.WriteLine(FormatXml(faultXml));
    }

    private static async Task RunWebSocketDemoAsync(string baseUrl, HttpClient http, string adminToken, string userToken)
    {
        Console.WriteLine("\n=== TASK 4: WEBSOCKET SUBSCRIPTION & LIVE NOTIFICATIONS (SAME CONNECTION) ===");

        var wsUri = new Uri(baseUrl.Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase)
            .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase) + "/ws/enrolments");

        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {userToken}");
        await ws.ConnectAsync(wsUri, CancellationToken.None);
        Console.WriteLine($"Connected to {wsUri}");

        // 1. Validation error check on same connection
        await SendTextAsync(ws, "{\"action\":\"subscribe\",\"resource_id\":\"UNKNOWN-999\"}");
        Console.WriteLine($"WS Validation Error: {await ReceiveTextAsync(ws)}");

        // 2. Valid subscription on same connection
        await SendTextAsync(ws, "{\"action\":\"subscribe\",\"resource_id\":\"4394-R1\"}");
        Console.WriteLine($"WS Subscribe Ack:    {await ReceiveTextAsync(ws)}");

        // 3. Perform REST CREATE, UPDATE, DELETE and receive all 3 events on the same open WS connection
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "api/enrolments")
        {
            Content = JsonContent(new { team_id = "ws-demo-team", course_id = "4394-R1", seats = 2 })
        };
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        using var createResp = await http.SendAsync(createReq);
        createResp.EnsureSuccessStatusCode();
        var createdJson = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var enrolmentId = createdJson.RootElement.GetProperty("id").GetString()!;
        Console.WriteLine($"WS Event (CREATED):   {await ReceiveTextAsync(ws)}");

        using var updateReq = new HttpRequestMessage(HttpMethod.Put, $"api/enrolments/{enrolmentId}")
        {
            Content = JsonContent(new { team_id = "ws-demo-team", course_id = "4394-R1", seats = 5 })
        };
        updateReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var updateResp = await http.SendAsync(updateReq);
        updateResp.EnsureSuccessStatusCode();
        Console.WriteLine($"WS Event (UPDATED):   {await ReceiveTextAsync(ws)}");

        using var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"api/enrolments/{enrolmentId}");
        deleteReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var deleteResp = await http.SendAsync(deleteReq);
        deleteResp.EnsureSuccessStatusCode();
        Console.WriteLine($"WS Event (CANCELLED): {await ReceiveTextAsync(ws)}");

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Demo complete", CancellationToken.None);
    }

    private static async Task RunSecurityDemoAsync(
        string baseUrl,
        HttpClient http,
        string signingKey,
        string issuer,
        string audience,
        string userToken,
        string adminToken)
    {
        Console.WriteLine("\n=== TASK 5: JWT AUTHENTICATION & ROLE-BASED ACCESS CONTROL ===");

        // REST missing, invalid signature, expired, wrong issuer, wrong audience
        var expiredToken = CreateJwt(signingKey, "dummy-student", "user", issuer, audience, TimeSpan.FromMinutes(-5));
        var wrongSigToken = CreateJwt("wrong-signing-key-that-is-at-least-32-bytes-long!!", "dummy-student", "user", issuer, audience, TimeSpan.FromMinutes(10));
        var wrongIssuerToken = CreateJwt(signingKey, "dummy-student", "user", "wrong-issuer", audience, TimeSpan.FromMinutes(10));
        var wrongAudienceToken = CreateJwt(signingKey, "dummy-student", "user", issuer, "wrong-audience", TimeSpan.FromMinutes(10));

        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", null, "REST missing token");
        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", wrongSigToken, "REST invalid signature");
        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", expiredToken, "REST expired token");
        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", wrongIssuerToken, "REST wrong issuer");
        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", wrongAudienceToken, "REST wrong audience");
        await PrintRestStatusAsync(http, HttpMethod.Get, "api/courses", userToken, "REST valid user token");

        // Create enrolment as non-admin user (allowed)
        using var createReq = new HttpRequestMessage(HttpMethod.Post, "api/enrolments")
        {
            Content = JsonContent(new { team_id = "sec-demo-team", course_id = "4394-R2", seats = 2 })
        };
        createReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", userToken);
        using var createResp = await http.SendAsync(createReq);
        Console.WriteLine($"REST POST /api/enrolments (non-admin user) -> {(int)createResp.StatusCode} {createResp.StatusCode}");
        createResp.EnsureSuccessStatusCode();
        var enrolmentId = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync())
            .RootElement.GetProperty("id").GetString()!;

        // Non-admin PUT and DELETE -> 403 Forbidden
        await PrintRestStatusAsync(
            http,
            HttpMethod.Put,
            $"api/enrolments/{enrolmentId}",
            userToken,
            "REST PUT (non-admin -> expect 403)",
            new { team_id = "sec-demo-team", course_id = "4394-R2", seats = 3 });
        await PrintRestStatusAsync(
            http,
            HttpMethod.Delete,
            $"api/enrolments/{enrolmentId}",
            userToken,
            "REST DELETE (non-admin -> expect 403)");

        // Admin PUT and DELETE -> 200 OK
        await PrintRestStatusAsync(
            http,
            HttpMethod.Put,
            $"api/enrolments/{enrolmentId}",
            adminToken,
            "REST PUT (admin -> expect 200)",
            new { team_id = "sec-demo-team", course_id = "4394-R2", seats = 3 });
        await PrintRestStatusAsync(
            http,
            HttpMethod.Delete,
            $"api/enrolments/{enrolmentId}",
            adminToken,
            "REST DELETE (admin -> expect 200)");

        // WebSocket handshake tests
        var wsUrl = baseUrl.Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase)
            .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase) + "/ws/enrolments";

        await TestWsHandshakeAsync(wsUrl, null, "WS missing token");
        await TestWsHandshakeAsync(wsUrl, expiredToken, "WS expired token");
        await TestWsHandshakeAsync(wsUrl, wrongSigToken, "WS invalid signature");
        await TestWsHandshakeAsync(wsUrl, userToken, "WS valid token");
    }

    private static async Task PrintRestStatusAsync(
        HttpClient http,
        HttpMethod method,
        string path,
        string? token,
        string label,
        object? body = null)
    {
        using var req = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        if (body is not null)
        {
            req.Content = JsonContent(body);
        }
        using var resp = await http.SendAsync(req);
        Console.WriteLine($"{label,-42} -> {(int)resp.StatusCode} {resp.StatusCode}");
    }

    private static async Task TestWsHandshakeAsync(string wsUrl, string? token, string label)
    {
        using var ws = new ClientWebSocket();
        if (token is not null)
        {
            ws.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        }

        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);
            Console.WriteLine($"{label,-42} -> 101 Switching Protocols (Connected)");
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "OK", CancellationToken.None);
        }
        catch (WebSocketException ex)
        {
            Console.WriteLine($"{label,-42} -> Rejected ({ex.Message})");
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> CallSoapGetAvailabilityAsync(HttpClient http, string resourceId)
    {
        var envelope =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soapenv:Envelope xmlns:soapenv=\"http://schemas.xmlsoap.org/soap/envelope/\" " +
            $"xmlns:avail=\"{SoapNamespace}\">" +
            "<soapenv:Header/>" +
            "<soapenv:Body>" +
            "<avail:GetCourseAvailability>" +
            $"<avail:resourceId>{WebUtility.HtmlEncode(resourceId)}</avail:resourceId>" +
            "</avail:GetCourseAvailability>" +
            "</soapenv:Body>" +
            "</soapenv:Envelope>";

        using var req = new HttpRequestMessage(HttpMethod.Post, "soap/availability")
        {
            Content = new StringContent(envelope, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", $"\"{SoapNamespace}/ISeatAvailabilitySoapService/GetCourseAvailability\"");

        using var resp = await http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        return (resp.StatusCode, body);
    }

    private static StringContent JsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private static string FormatXml(string xml)
    {
        try
        {
            return XDocument.Parse(xml).ToString();
        }
        catch
        {
            return xml;
        }
    }

    private static async Task SendTextAsync(ClientWebSocket ws, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            ms.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string CreateJwt(
        string signingKey,
        string subject,
        string role,
        string issuer,
        string audience,
        TimeSpan lifetime)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var exp = now + (long)lifetime.TotalSeconds;

        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var payloadJson = JsonSerializer.Serialize(new
        {
            sub = subject,
            role,
            iss = issuer,
            aud = audience,
            iat = now,
            nbf = Math.Min(now - 5, exp - 5),
            exp
        });
        var payload = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{header}.{payload}";

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingKey));
        var sig = Base64UrlEncode(hmac.ComputeHash(Encoding.UTF8.GetBytes(signingInput)));
        return $"{signingInput}.{sig}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
