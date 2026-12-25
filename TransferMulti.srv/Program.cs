using Microsoft.AspNetCore.Server.Kestrel.Core;
using TransferMulti.srv.Models.FileTransfer;
using TransferMulti.srv.Hubs;

namespace TransferMulti.srv
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

#if !DEBUG
            var port = builder.Configuration.GetValue<int?>("Port") ?? 80;
            builder.WebHost.ConfigureKestrel((context, options) =>
            {
                options.ListenAnyIP(port, listenOptions =>
                {
                    listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
                });
            });
#endif

            builder.Services.AddCors(options =>
            {
                options.AddPolicy("AllowAll", b =>
                {
                    b.SetIsOriginAllowed(origin => true)
                     .AllowAnyMethod()
                     .AllowAnyHeader();
                });
            });

            builder.Services.AddSignalR(options =>
            {
                // Sonde effectue sur le SDK 11 : la taille maximale de message recu vaut null
                // (illimitee) cote serveur comme cote client. Le relais transporte des blocs de
                // 256 Ko ; on borne explicitement a 1 Mo pour proteger la memoire du serveur
                // contre un client qui enverrait des messages de taille arbitraire.
                options.MaximumReceiveMessageSize = 1024 * 1024;
            })
            // Protocole MessagePack : les byte[] du relais restent du binaire. En JSON, un byte[]
            // est transcode en base64 (+33 % de bande passante et CPU de stringification aux deux bouts).
            .AddMessagePackProtocol();

            // Réglages des salles : section « Rooms » de la configuration (identiques aux
            // valeurs codées precedentement si la section est absente).
            var rooms = builder.Configuration.GetSection("Rooms");
            RoomSettings.Active = new RoomSettings
            {
                ExpirationMinutes = rooms.GetValue("ExpirationMinutes", 5),
                MinRoomId = rooms.GetValue("MinRoomId", 1000),
                MaxRoomId = rooms.GetValue("MaxRoomId", 9998),
            };
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen();
            builder.Services.AddHealthChecks();

            var app = builder.Build();

            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            app.UseRouting();
            app.UseCors("AllowAll");
            app.UseAuthorization();
            app.MapHub<FileTransferHub>("/file-transfer-hub").RequireCors("AllowAll");
            // Endpoint de sante pour le deploiement blue/green Jenkins (reponse textuelle «Healthy»)
            app.MapHealthChecks("/health");

            app.Run();
        }
    }
}
