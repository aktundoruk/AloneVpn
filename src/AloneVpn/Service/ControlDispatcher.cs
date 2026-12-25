using System.Text.Json;
using AloneVpn.Ipc;

namespace AloneVpn.Service;

/// <summary>
/// Turns one request line into one response line. It knows nothing about
/// pipes or sockets, which keeps the protocol testable on its own.
/// </summary>
internal sealed class ControlDispatcher(ITunnelController tunnel, ServiceStore store, LogBuffer log)
{
    /// <param name="caller">The user who sent the request, where the transport knows.</param>
    public string Handle(string requestLine, CallerIdentity? caller = null)
    {
        var id = 0;
        try
        {
            var request = JsonSerializer.Deserialize<Request>(requestLine, Protocol.Json)
                ?? throw new JsonException("empty request");
            id = request.Id;
            var result = Invoke(request, caller);
            return Serialize(new Response(id, true, JsonSerializer.SerializeToElement(result, Protocol.Json)));
        }
        catch (UserError e)
        {
            return Serialize(new Response(id, false, Error: e.Message));
        }
        catch (JsonException)
        {
            return Serialize(new Response(id, false, Error: "Geçersiz istek."));
        }
        catch (Exception e)
        {
            // A fault in one request must not take the service down; record it for diagnosis.
            log.Add($"İstek işlenirken hata: {e.GetType().Name}: {e.Message}");
            return Serialize(new Response(id, false, Error: "Serviste beklenmeyen bir hata oluştu; günlüğe bakın."));
        }
    }

    private object Invoke(Request request, CallerIdentity? caller)
    {
        switch (request.Method)
        {
            case Methods.Launch:
                tunnel.Launch(caller, Parameters<LaunchRequest>(request));
                return tunnel.Status();

            case Methods.Status:
                return tunnel.Status();

            case Methods.Connect:
                tunnel.Connect(Parameters<ProfileIdRequest>(request).ProfileId);
                return tunnel.Status();

            case Methods.Disconnect:
                tunnel.Disconnect();
                return tunnel.Status();

            case Methods.SetMode:
                tunnel.SetMode(Parameters<ModeRequest>(request).Mode);
                return tunnel.Status();

            case Methods.SetDns:
                tunnel.SetDnsThroughTunnel(Parameters<DnsRequest>(request).ThroughTunnel);
                return tunnel.Status();

            case Methods.ListProfiles:
                return store.Profiles();

            case Methods.ImportProfile:
            {
                var import = Parameters<ImportProfileRequest>(request);
                return store.Import(import.Name ?? "", import.Content ?? "");
            }

            case Methods.UpdateProfile:
            {
                var update = Parameters<UpdateProfileRequest>(request);
                var status = tunnel.Status();
                // Renaming is harmless at any time; the settings of a tunnel that is up are not swapped under it.
                if (update.Content is not null
                    && status.Phase != TunnelPhase.Disconnected && status.ProfileId == update.ProfileId)
                    throw new UserError("Kullanımdaki sunucunun bağlantı bilgileri değiştirilemez; önce bağlantıyı kesin.");
                return store.Update(update.ProfileId, update.Name, update.Content);
            }

            case Methods.DeleteProfile:
            {
                var profileId = Parameters<ProfileIdRequest>(request).ProfileId;
                var status = tunnel.Status();
                if (status.Phase != TunnelPhase.Disconnected && status.ProfileId == profileId)
                    throw new UserError("Kullanımdaki profil silinemez; önce bağlantıyı kesin.");
                store.Delete(profileId);
                return store.Profiles();
            }

            case Methods.SetCredentials:
            {
                var credentials = Parameters<CredentialsRequest>(request);
                store.SetCredentials(credentials.ProfileId, credentials.Username ?? "", credentials.Password ?? "");
                return store.Profiles();
            }

            case Methods.GetApps:
                return new AppsDto(store.Apps());

            case Methods.SetApps:
                store.SetApps(Parameters<AppsDto>(request).Apps ?? []);
                tunnel.AppsChanged();
                return new AppsDto(store.Apps());

            case Methods.Log:
            {
                var (last, lines) = log.After(request.Params is null ? 0 : Parameters<LogRequest>(request).After);
                return new LogDto(last, lines);
            }

            default:
                throw new UserError($"Bilinmeyen komut: {request.Method}");
        }
    }

    private static T Parameters<T>(Request request) =>
        (request.Params is { } element ? element.Deserialize<T>(Protocol.Json) : default)
        ?? throw new UserError("Bu komut için parametre gerekli.");

    private static string Serialize(Response response) => JsonSerializer.Serialize(response, Protocol.Json);
}
