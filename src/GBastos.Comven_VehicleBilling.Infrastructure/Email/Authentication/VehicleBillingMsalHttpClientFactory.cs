using Microsoft.Identity.Client;
using System.Net.Sockets;

namespace Comven_VehicleBilling.Infrastructure.Email.Authentication;

internal sealed class VehicleBillingMsalHttpClientFactory : IMsalHttpClientFactory, IDisposable
{
    private readonly HttpClient _httpClient;

    public VehicleBillingMsalHttpClientFactory()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),

            ConnectCallback = async (context, cancellationToken) =>
            {
                var tcp = new TcpClient(AddressFamily.InterNetwork);

                try
                {
                    await tcp.ConnectAsync(
                        context.DnsEndPoint.Host,
                        context.DnsEndPoint.Port,
                        cancellationToken);

                    return tcp.GetStream();
                }
                catch
                {
                    tcp.Dispose();
                    throw;
                }
            }
        };

        _httpClient = new HttpClient(handler);
    }

    public HttpClient GetHttpClient()
    {
        return _httpClient;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}