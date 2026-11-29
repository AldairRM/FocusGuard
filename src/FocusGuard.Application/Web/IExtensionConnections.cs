namespace FocusGuard.Application.Web;

/// <summary>Quantas extensões (via NativeHost) estão conectadas ao motor, para o painel mostrar.</summary>
public interface IExtensionConnections
{
    int ConnectedClients { get; }

    /// <summary>Pode vir de thread de segundo plano.</summary>
    event EventHandler? ConnectionsChanged;
}
