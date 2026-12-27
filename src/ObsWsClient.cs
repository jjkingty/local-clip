using System;
using System.Collections.Generic;
using System.IO;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace LocalClip
{
    public sealed class ObsWsResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public Dictionary<string, object> ResponseData { get; set; }

        public static ObsWsResult Ok(string message, Dictionary<string, object> data = null)
        {
            return new ObsWsResult { Success = true, Message = message, ResponseData = data };
        }

        public static ObsWsResult Fail(string message)
        {
            return new ObsWsResult { Success = false, Message = message };
        }
    }

    public static class ObsWsClient
    {
        private static readonly string ObsConfigPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"obs-studio\plugin_config\obs-websocket\config.json");

        public static string ComputeAuthToken(string password, string salt, string challenge)
        {
            if (password == null) password = string.Empty;
            if (salt == null) salt = string.Empty;
            if (challenge == null) challenge = string.Empty;

            using (var sha = SHA256.Create())
            {
                string secret = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(password + salt)));
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(secret + challenge)));
            }
        }

        public static ObsWsResult SaveReplayBuffer(ObsConfig obsCfg, int timeoutMs = 4000)
        {
            return SendRequest(obsCfg, "SaveReplayBuffer", null, timeoutMs);
        }

        public static ObsWsResult StopReplayBuffer(ObsConfig obsCfg, int timeoutMs = 3000)
        {
            return SendRequest(obsCfg, "StopReplayBuffer", null, timeoutMs);
        }

        public static ObsWsResult GetReplayBufferStatus(ObsConfig obsCfg, int timeoutMs = 2500)
        {
            return SendRequest(obsCfg, "GetReplayBufferStatus", null, timeoutMs);
        }

        private static ObsWsResult SendRequest(ObsConfig obsCfg, string requestType, Dictionary<string, object> requestData, int timeoutMs)
        {
            string host = (obsCfg != null && !string.IsNullOrWhiteSpace(obsCfg.wsHost)) ? obsCfg.wsHost.Trim() : "127.0.0.1";
            int port;
            bool authRequired;
            string password;
            string cfgError;

            if (!TryReadObsWsConfig(obsCfg, out port, out authRequired, out password, out cfgError))
                return ObsWsResult.Fail(cfgError);

            try
            {
                return SendRequestAsync(host, port, authRequired, password, requestType, requestData, timeoutMs)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (OperationCanceledException)
            {
                return ObsWsResult.Fail("Timed out connecting to OBS WebSocket on " + host + ":" + port + ".");
            }
            catch (Exception ex)
            {
                return ObsWsResult.Fail("OBS WebSocket error: " + ex.Message);
            }
        }

        private static bool TryReadObsWsConfig(ObsConfig obsCfg, out int port, out bool authRequired, out string password, out string error)
        {
            port = (obsCfg != null && obsCfg.wsPort > 0) ? obsCfg.wsPort : 4455;
            authRequired = true;
            password = string.Empty;
            error = null;

            if (!File.Exists(ObsConfigPath))
            {
                error = "OBS WebSocket config not found at " + ObsConfigPath;
                return false;
            }

            try
            {
                var serializer = new JavaScriptSerializer();
                var dict = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(ObsConfigPath));
                if (dict == null)
                {
                    error = "OBS WebSocket config is empty.";
                    return false;
                }

                object enabledObj;
                if (dict.TryGetValue("server_enabled", out enabledObj) && enabledObj is bool && !(bool)enabledObj)
                {
                    error = "OBS WebSocket server is disabled in OBS settings.";
                    return false;
                }

                if (obsCfg == null || obsCfg.wsPort <= 0)
                {
                    object portObj;
                    if (dict.TryGetValue("server_port", out portObj) && portObj != null)
                        port = Convert.ToInt32(portObj);
                }

                object authObj;
                if (dict.TryGetValue("auth_required", out authObj) && authObj is bool)
                    authRequired = (bool)authObj;

                object passObj;
                if (dict.TryGetValue("server_password", out passObj) && passObj != null)
                    password = Convert.ToString(passObj);

                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to parse OBS WebSocket config: " + ex.Message;
                return false;
            }
        }

        private static async Task<ObsWsResult> SendRequestAsync(
            string host,
            int port,
            bool authRequired,
            string password,
            string requestType,
            Dictionary<string, object> requestData,
            int timeoutMs)
        {
            var serializer = new JavaScriptSerializer();
            using (var cts = new CancellationTokenSource(timeoutMs))
            using (var ws = new ClientWebSocket())
            {
                await ws.ConnectAsync(new Uri("ws://" + host + ":" + port), cts.Token).ConfigureAwait(false);

                var hello = serializer.Deserialize<Dictionary<string, object>>(await ReceiveTextAsync(ws, cts.Token).ConfigureAwait(false));
                if (hello == null || GetInt(hello, "op", -1) != 0)
                    return ObsWsResult.Fail("Unexpected OBS WebSocket greeting.");

                var helloData = GetDict(hello, "d");
                var identifyData = new Dictionary<string, object>
                {
                    { "rpcVersion", 1 },
                    { "eventSubscriptions", 0 }
                };

                var authInfo = helloData != null ? GetDict(helloData, "authentication") : null;
                if (authInfo != null && authRequired)
                {
                    identifyData["authentication"] = ComputeAuthToken(
                        password,
                        GetString(authInfo, "salt"),
                        GetString(authInfo, "challenge"));
                }

                await SendJsonAsync(ws, serializer, new Dictionary<string, object> { { "op", 1 }, { "d", identifyData } }, cts.Token).ConfigureAwait(false);

                var identified = serializer.Deserialize<Dictionary<string, object>>(await ReceiveTextAsync(ws, cts.Token).ConfigureAwait(false));
                if (identified == null || GetInt(identified, "op", -1) != 2)
                    return ObsWsResult.Fail("OBS WebSocket authentication failed.");

                string reqId = Guid.NewGuid().ToString("N");
                var reqPayload = new Dictionary<string, object>
                {
                    { "requestType", requestType },
                    { "requestId", reqId }
                };
                if (requestData != null)
                    reqPayload["requestData"] = requestData;

                await SendJsonAsync(ws, serializer, new Dictionary<string, object> { { "op", 6 }, { "d", reqPayload } }, cts.Token).ConfigureAwait(false);

                while (true)
                {
                    var resp = serializer.Deserialize<Dictionary<string, object>>(await ReceiveTextAsync(ws, cts.Token).ConfigureAwait(false));
                    if (resp == null || GetInt(resp, "op", -1) != 7)
                        continue;

                    var respData = GetDict(resp, "d");
                    if (respData == null || GetString(respData, "requestId") != reqId)
                        continue;

                    var status = GetDict(respData, "requestStatus");
                    bool ok = status != null && status.ContainsKey("result") && Convert.ToBoolean(status["result"]);
                    string comment = status != null ? GetString(status, "comment") : string.Empty;
                    int code = status != null ? GetInt(status, "code", -1) : -1;
                    var outData = GetDict(respData, "responseData");

                    try
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false);
                    }
                    catch
                    {
                    }

                    if (ok) return ObsWsResult.Ok(requestType + " succeeded.", outData);
                    return ObsWsResult.Fail(string.Format("{0} failed (code {1}): {2}", requestType, code, comment));
                }
            }
        }

        private static async Task SendJsonAsync(ClientWebSocket ws, JavaScriptSerializer serializer, object obj, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(serializer.Serialize(obj));
            await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[4096];
            using (var ms = new MemoryStream())
            {
                while (true)
                {
                    var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                        throw new InvalidOperationException("OBS WebSocket closed connection (check password/auth).");
                    if (result.Count > 0)
                        ms.Write(buffer, 0, result.Count);
                    if (result.EndOfMessage)
                        return Encoding.UTF8.GetString(ms.ToArray());
                }
            }
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> parent, string key)
        {
            object val;
            if (parent != null && parent.TryGetValue(key, out val))
                return val as Dictionary<string, object>;
            return null;
        }

        private static int GetInt(Dictionary<string, object> parent, string key, int fallback)
        {
            object val;
            if (parent != null && parent.TryGetValue(key, out val) && val != null)
                return Convert.ToInt32(val);
            return fallback;
        }

        private static string GetString(Dictionary<string, object> parent, string key)
        {
            object val;
            if (parent != null && parent.TryGetValue(key, out val) && val != null)
                return Convert.ToString(val);
            return string.Empty;
        }
    }
}
