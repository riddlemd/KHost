using KHost.Abstractions.Messaging;
using KHost.Abstractions.Messaging.Messages;
using KHost.Abstractions.Models;
using KHost.Abstractions.Services;
using KHost.IPC.SignalR.Contracts;
using Microsoft.Extensions.DependencyInjection;
using QRCoder;

namespace KHost.Domain.Services.Displays.LocalScreen.Components;

/// <summary>The guest QR code: the venue's chosen source's offer, encoded here.</summary>
/// <remarks>Whether there is an offer at all (no source chosen, the layout leaving it off, a venue
/// hiding it during a song) is <see cref="IQrCodeOfferService"/>'s answer, the same one a plugin
/// display reads. Where it goes and how big is the layout's.</remarks>
internal sealed class GuestQrCodeSource : IScreenComponentSource
{
    /// <summary>One module of white: the standard four-module border reads as a slab over video.</summary>
    internal const int DefaultSafeZone = 1;

    // Every venue edit and every song redraws the code, and the picture only changes when the
    // payload does. Encoding a few times a minute for an unchanged string is work for nothing.
    private readonly Dictionary<string, (string Image, int Modules)> _encoded = [];

    public ScreenItem Item => ScreenItem.GuestQrCode;

    /// <summary>The offer moving, and the mic: a venue may hide the code while someone sings.</summary>
    public IDisposable Watch(IMessageBroker broker, Action changed)
    {
        var subscriptions = new SubscriptionSet();
        subscriptions.Add(broker.Subscribe<QrCodeOfferChanged>(_ => changed()));
        subscriptions.Add(broker.Subscribe<PlaybackChanged>(_ => changed()));
        return subscriptions;
    }

    public async Task<ScreenComponentContent?> ReadAsync(ScreenComponentContext context, CancellationToken cancellationToken = default)
    {
        if (context.Services?.GetService<IQrCodeOfferService>() is not { } codes
            || await codes.ReadOfferAsync(cancellationToken) is not { } offer)
            return null;

        var (image, modules) = Encode(offer.Payload);

        return new QrCodeContent
        {
            ImageUrl = image,
            Modules = modules,
            Caption = offer.Caption,

            // Resolved here, not on the screen, which decides nothing.
            SafeZone = offer.SafeZone ?? DefaultSafeZone,
        };
    }

    /// <summary>Encodes the payload as an SVG at the lowest correction level, fewer modules.</summary>
    internal static (string Image, int Modules) EncodeQrCode(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.L);

        // One unit per module, so every size the screen asks for is an exact multiple of the grid.
        // No quiet zone drawn in: the screen paints that margin, so a corner can be as tight as it likes.
        var svg = new SvgQRCode(data).GetGraphic(1, "#000000", "#ffffff", drawQuietZones: false);

        // ModuleMatrix counts the quiet zone whether or not it is drawn, so the eight rows and
        // columns of it come off: what the screen sizes against has to be what is in the picture.
        return (
            $"data:image/svg+xml;base64,{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(svg))}",
            data.ModuleMatrix.Count - 8);
    }

    /// <summary>The payload's code, encoded once per payload.</summary>
    private (string Image, int Modules) Encode(string payload)
    {
        lock (_encoded)
        {
            if (_encoded.TryGetValue(payload, out var cached))
                return cached;
        }

        var encoded = EncodeQrCode(payload);

        lock (_encoded)
        {
            _encoded[payload] = encoded;
        }

        return encoded;
    }
}
