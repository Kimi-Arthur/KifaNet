using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using NLog;

namespace Kifa.Service;

public class KifaServiceRestClient {
    public static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    public static HttpClient Client {
        get => field ??= new HttpClient(CreateHandler()) {
            Timeout = TimeSpan.FromMinutes(15)
        };
        set => field = value;
    }

    static SocketsHttpHandler CreateHandler() {
        var handler = new SocketsHttpHandler {
            ConnectCallback = async (context, cancellationToken) => {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) {
                    NoDelay = true
                };
                try {
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive,
                        true);
                    socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime,
                        60);
                    socket.SetSocketOption(SocketOptionLevel.Tcp,
                        SocketOptionName.TcpKeepAliveInterval, 15);
                    socket.SetSocketOption(SocketOptionLevel.Tcp,
                        SocketOptionName.TcpKeepAliveRetryCount, 5);
                    return new NetworkStream(socket, ownsSocket: true);
                } catch {
                    socket.Dispose();
                    throw;
                }
            }
        };

        if (ClientCertPath != null) {
            handler.SslOptions.ClientCertificates = [
                X509CertificateLoader.LoadPkcs12FromFile(ClientCertPath, ClientCertPassword)
            ];
        }

        return handler;
    }

    // Should probably be ending with `/api`.
    public static string ServerAddress { get; set; } = "http://www.kifa.ga/api";

    // pfx cert path.
    public static string? ClientCertPath { get; set; }

    // pfx cert password.
    public static string? ClientCertPassword { get; set; }

    public static string FormatUrl(string modelId, string path,
        IEnumerable<(string Key, object? Value)>? parameters = null,
        KifaDataOptions? options = null) {
        var paramList = parameters?.Where(p => p.Value != null)
            .Select(p => $"{p.Key}={FormatValue(p.Value!)}").ToList() ?? [];
        if (options != null) {
            paramList.AddRange(options.GetUrlParameters().Where(p => p.Value != null)
                .Select(p => $"{p.Key}={FormatValue(p.Value!)}"));
        }

        return $"{ServerAddress}/{modelId}/" + path + (paramList.Count > 0
            ? $"?{string.Join("&", paramList)}"
            : "");
    }

    public static string FormatValue(object value)
        => Uri.EscapeDataString(value.ToString()!);

    public static void HandleException(Exception ex, int index, string message) {
        if (index >= 5 || ex is KifaActionFailedException || ex is HttpRequestException {
                InnerException: SocketException {
                    Message: "Device not configured"
                }
            } || ex is HttpRequestException {
                StatusCode: HttpStatusCode.NotFound
            }) {
            throw ex;
        }

        Logger.Warn(ex, $"{message} ({index})");
        Thread.Sleep(TimeSpan.FromSeconds(5));
    }
}

public class KifaServiceRestClient<TDataModel> : BaseKifaServiceClient<TDataModel>,
    KifaRpcClient
    where TDataModel : DataModel, WithModelId<TDataModel> {
    public override KifaActionResult Update(TDataModel data)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
            var request = new HttpRequestMessage(new HttpMethod("PATCH"),
                GetUrl(Uri.EscapeDataString(data.Id.Checked()))) {
                Content = new StringContent(data.ToJson(), Encoding.UTF8, "application/json")
            };

            return KifaServiceRestClient.Client.GetObject<KifaActionResult>(request) ??
                   KifaActionResult.UnknownError();
        }, (ex, i) => HandleException(ex, i, $"Failure in PATCH {ModelId}({data.Id})")));

    public override KifaActionResult Update(List<TDataModel> data)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
                var request = new HttpRequestMessage(new HttpMethod("PATCH"), GetUrl("$")) {
                    Content = new StringContent(data.ToJson(), Encoding.UTF8, "application/json")
                };

                return KifaServiceRestClient.Client.GetObject<KifaBatchActionResult>(request) ??
                       KifaActionResult.UnknownError();
            },
            (ex, i) => HandleException(ex, i,
                $"Failure in PATCH {ModelId}({string.Join(", ", data.Select(item => item.Id))})")));


    public override KifaActionResult Set(TDataModel data)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
            var request = new HttpRequestMessage(HttpMethod.Post,
                GetUrl(Uri.EscapeDataString(data.Id.Checked()))) {
                Content = new StringContent(data.ToJson(), Encoding.UTF8, "application/json")
            };

            return KifaServiceRestClient.Client.GetObject<KifaActionResult>(request) ??
                   KifaActionResult.UnknownError();
        }, (ex, i) => HandleException(ex, i, $"Failure in POST {ModelId}({data.Id})")));

    public override KifaActionResult Set(List<TDataModel> data)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
                var request = new HttpRequestMessage(HttpMethod.Post, GetUrl("$")) {
                    Content = new StringContent(data.ToJson(), Encoding.UTF8, "application/json")
                };

                return KifaServiceRestClient.Client.GetObject<KifaBatchActionResult>(request) ??
                       KifaActionResult.UnknownError();
                ;
            },
            (ex, i) => HandleException(ex, i,
                $"Failure in POST {ModelId}({string.Join(", ", data.Select(item => item.Id))})")));

    public override SortedDictionary<string, TDataModel> List(string folder = "",
        bool recursive = true, KifaDataOptions? options = null)
        => Retry.Run(() => {
            var request = new HttpRequestMessage(HttpMethod.Get,
                GetUrl("", [("recursive", recursive), ("folder", folder)], options));

            var result = KifaServiceRestClient.Client
                             .GetObject<SortedDictionary<string, TDataModel>>(request) ??
                         new SortedDictionary<string, TDataModel>(StringComparer.Ordinal);
            foreach (var kv in result) {
                kv.Value.Id = kv.Key;
            }

            return result;
        }, (ex, i) => HandleException(ex, i, $"Failure in LIST {ModelId}"));

    public override TDataModel? Get(string id, KifaDataOptions? options = null)
        => Retry.Run(() => {
            var request = new HttpRequestMessage(HttpMethod.Get,
                GetUrl(Uri.EscapeDataString(id), options: options));

            return KifaServiceRestClient.Client.GetObject<TDataModel>(request);
        }, (ex, i) => HandleException(ex, i, $"Failure in GET {ModelId}({id})"));

    public override List<TDataModel?> Get(List<string> ids, KifaDataOptions? options = null)
        => ids.Count != 0
            ? Retry.Run(() => {
                    var request =
                        new HttpRequestMessage(HttpMethod.Get, GetUrl("$", options: options)) {
                            // Not supported by HTTP spec.
                            Content = new StringContent(ids.ToJson(), Encoding.UTF8,
                                "application/json")
                        };

                    return KifaServiceRestClient.Client.GetObject<List<TDataModel?>>(request)!;
                },
                (ex, i) => HandleException(ex, i,
                    $"Failure in GET {ModelId}({string.Join(", ", ids)})"))
            : [];

    public override KifaActionResult Link(string targetId, string linkId)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
                var request = new HttpRequestMessage(HttpMethod.Post, GetUrl("^")) {
                    Content = new StringContent(new List<string> {
                        targetId,
                        linkId
                    }.ToJson(), Encoding.UTF8, "application/json")
                };

                return KifaServiceRestClient.Client.GetObject<KifaBatchActionResult>(request)
                           ?.Results.FirstOrDefault()?.Result ??
                       KifaActionResult.UnknownError();
            },
            (ex, i) => HandleException(ex, i,
                $"Failure in LINK {ModelId}({linkId}) to {ModelId}({targetId})")));

    public override KifaActionResult Delete(string id)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
            var request =
                new HttpRequestMessage(HttpMethod.Delete, GetUrl(Uri.EscapeDataString(id)));

            return KifaServiceRestClient.Client.GetObject<KifaActionResult>(request) ??
                   KifaActionResult.UnknownError();
        }, (ex, i) => HandleException(ex, i, $"Failure in DELETE {ModelId}({id})")));

    public override KifaActionResult Delete(List<string> ids)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
                var request = new HttpRequestMessage(HttpMethod.Delete, GetUrl("$")) {
                    Content = new StringContent(ids.ToJson(), Encoding.UTF8, "application/json")
                };

                return KifaServiceRestClient.Client.GetObject<KifaBatchActionResult>(request) ??
                       KifaActionResult.UnknownError();
            },
            (ex, i) => HandleException(ex, i,
                $"Failure in DELETE {ModelId}({string.Join(", ", ids)})")));

    public KifaActionResult Call(string action, object? parameters = null)
        => KifaActionResult.FromAction(() => Retry.Run(() => {
                var request = new HttpRequestMessage(HttpMethod.Post, GetUrl($"${action}"));

                if (parameters != null) {
                    request.Content = new StringContent(parameters.ToJson(), Encoding.UTF8,
                        "application/json");
                }

                return KifaServiceRestClient.Client.GetObject<KifaBatchActionResult>(request) ??
                       KifaActionResult.UnknownError();
            },
            (ex, i) => HandleException(ex, i, $"Failure in CALL {ModelId}.{action}")));

    public TResponse? Call<TResponse>(string action, object? parameters = null) {
        return Retry.Run(() => {
            var request = new HttpRequestMessage(HttpMethod.Post, GetUrl($"${action}"));

            if (parameters != null) {
                request.Content = new StringContent(parameters.ToJson(), Encoding.UTF8,
                    "application/json");
            }

            var result =
                KifaServiceRestClient.Client.GetObject<KifaActionResult<TResponse>>(request);
            if (result is {
                    Status: KifaActionStatus.OK
                }) {
                return result.Value;
            }

            throw new KifaActionFailedException(result ?? KifaActionResult.UnknownError());
        }, (ex, i) => HandleException(ex, i, $"Failure in CALL {ModelId}.{action}"));
    }

    string GetUrl(string path, IEnumerable<(string Key, object? Value)>? parameters = null,
        KifaDataOptions? options = null)
        => KifaServiceRestClient.FormatUrl(ModelId, path, parameters, options);

    static void HandleException(Exception ex, int index, string message)
        => KifaServiceRestClient.HandleException(ex, index, message);

    static CacheControlHeaderValue GetCacheHeaderValue(bool? refresh)
        => CacheControlHeaderValue.Parse(refresh == true ? "no-cache" :
            refresh == false ? "only-if-cached" : "");
}
