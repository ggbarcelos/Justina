using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Justina.Dashboard.Client.Features.Notifications;

public partial class NotificationPreferences : IAsyncDisposable
{
    private PushState _state = new();
    private DotNetObjectReference<NotificationPreferences>? _reference;
    private bool _loading = true;
    private bool _busy;
    private string? _error;

    protected override async Task OnInitializedAsync()
    {
        _reference = DotNetObjectReference.Create(this);
        try
        {
            _state = await JS.InvokeAsync<PushState>("justinaPush.initialize", _reference);
        }
        catch (JSException)
        {
            _error = "O controle de notificações não pôde ser carregado. Atualize o painel e tente novamente.";
        }
        finally
        {
            _loading = false;
        }
    }

    [JSInvokable]
    public Task ReceivePushState(PushState state) => InvokeAsync(() =>
    {
        _state = state;
        _loading = false;
        StateHasChanged();
    });

    private async Task ActivateAsync() => await RunPushActionAsync("activate");

    private async Task DeactivateAsync() => await RunPushActionAsync("deactivate");

    private async Task RunPushActionAsync(string action)
    {
        _busy = true;
        _error = null;
        try
        {
            _state = await JS.InvokeAsync<PushState>($"justinaPush.{action}");
        }
        catch (JSException)
        {
            _error = "Não foi possível alterar as notificações. Verifique sua conexão e tente novamente.";
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task RefreshAsync()
    {
        _busy = true;
        _error = null;
        try
        {
            _state = await JS.InvokeAsync<PushState>("justinaPush.reconcile");
        }
        catch (JSException)
        {
            _error = "Não foi possível atualizar o estado das notificações.";
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task UpdatePreferenceAsync(PushPreference preference, bool isEnabled)
    {
        _busy = true;
        _error = null;
        try
        {
            await JS.InvokeVoidAsync("justinaPush.updatePreference", new
            {
                eventType = preference.EventType,
                isEnabled,
                version = preference.Version
            });
            _state = await JS.InvokeAsync<PushState>("justinaPush.reconcile");
        }
        catch (JSException)
        {
            const string error = "A preferência não foi salva. Atualize a lista antes de tentar novamente.";
            await RefreshAsync();
            _error = error;
        }
        finally
        {
            _busy = false;
        }
    }

    private string EventLabel(string eventType) => eventType switch
    {
        "attendance.created" => "Novo atendimento",
        "attendance.updated" => "Atualização de atendimento",
        "lead.registered" => "Novo lead",
        "meeting.requested" => "Parceiro solicitou uma reunião",
        "meeting.forwarded" => "Pedido encaminhado para agendamento",
        "meeting.participant.assigned" => "Reunião encaminhada para você",
        "meeting.scheduled" => "Reunião agendada",
        _ => eventType
    };

    public async ValueTask DisposeAsync()
    {
        if (_reference is null)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("justinaPush.disposePage", _reference);
        }
        catch (JSDisconnectedException)
        {
            // The page can close before the browser acknowledges component cleanup.
        }

        _reference.Dispose();
    }

    public sealed class PushState
    {
        public PushState() { }
        public bool Supported { get; set; }
        public string Permission { get; set; } = "default";
        public bool ConfigurationAvailable { get; set; }
        public bool NativeSubscription { get; set; }
        public int ActiveSubscriptions { get; set; }
        public List<PushPreference> Preferences { get; set; } = [];
        public string Message { get; set; } = "";
        public string Level { get; set; } = "info";

        public bool CanActivate => Supported && ConfigurationAvailable && Permission != "denied";
        public bool CanDeactivate => NativeSubscription || ActiveSubscriptions > 0;
    }

    public sealed class PushPreference
    {
        public PushPreference() { }
        public string EventType { get; set; } = "";
        public string Channel { get; set; } = "push";
        public bool IsEnabled { get; set; }
        public long? Version { get; set; }
        public bool IsRequired { get; set; }
    }
}
