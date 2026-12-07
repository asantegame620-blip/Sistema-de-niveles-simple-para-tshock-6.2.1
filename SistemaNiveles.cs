using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using TerrariaApi.Server;
using TShockAPI;
using TShockAPI.Hooks;

namespace SistemaNiveles
{
    [ApiVersion(2, 1)]
    public class SistemaNivelesPlugin : TerrariaPlugin
    {
        public override string Name => "SistemaNivelesRPG";
        public override Version Version => new Version(1, 5, 0);
        public override string Author => "TuUsuario";
        public override string Description => "Sistema de niveles 1-250 (+40% XP/nivel) con texto flotante, vida y mana sin SSC.";

        private ConfiguracionNiveles config = new();
        private Dictionary<string, DatosJugador> baseDatos = new();
        private int contadorTicks = 0;

        private string RutaConfig => Path.Combine(TShock.SavePath, "niveles_config.json");
        private string RutaDatos => Path.Combine(TShock.SavePath, "niveles_rpg.json");

        public SistemaNivelesPlugin(Main game) : base(game) { }

        public override void Initialize()
        {
            CargarConfiguracion();
            CargarDatos();

            ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
            ServerApi.Hooks.WorldSave.Register(this, _ => GuardarDatos());
            ServerApi.Hooks.NetGreetPlayer.Register(this, args => AplicarEstadisticas(TShock.Players[args.Who]));
            PlayerHooks.PlayerPostLogin += args => AplicarEstadisticas(args.Player);

            Commands.ChatCommands.Add(new Command("niveles.usar", ComandoNivel, "nivel", "lvl"));
            Commands.ChatCommands.Add(new Command("niveles.admin", ComandoSetNivel, "setnivel"));
            Commands.ChatCommands.Add(new Command("niveles.admin", ComandoRecargar, "nivelreload"));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                GuardarDatos();
                ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
            }
            base.Dispose(disposing);
        }

        private string ObtenerClaveJugador(TSPlayer jugador) =>
            jugador.IsLoggedIn ? jugador.Account.Name : jugador.Name;

        private long ObtenerXpRequerida(int nivel) =>
            nivel >= config.NivelMaximo ? 0 : (long)Math.Floor(config.XpBase * Math.Pow(config.MultiplicadorPorNivel, nivel - 1));

        private DatosJugador ObtenerDatos(TSPlayer jugador)
        {
            string clave = ObtenerClaveJugador(jugador);
            if (!baseDatos.TryGetValue(clave, out var datos))
                baseDatos[clave] = datos = new DatosJugador();
            return datos;
        }

        private void AplicarEstadisticas(TSPlayer? jugador)
        {
            if (jugador == null || jugador.TPlayer == null || !jugador.Active) return;

            var datos = ObtenerDatos(jugador);
            int extra = Math.Max(0, datos.Nivel - 1);

            int vidaSinBonus = jugador.TPlayer.statLifeMax - (extra * config.VidaPorNivel);
            int manaSinBonus = jugador.TPlayer.statManaMax - (extra * config.ManaPorNivel);

            if (vidaSinBonus >= 100) datos.VidaBase = vidaSinBonus;
            if (manaSinBonus >= 20) datos.ManaBase = manaSinBonus;

            int vidaTotal = datos.VidaBase + (extra * config.VidaPorNivel);
            int manaTotal = datos.ManaBase + (extra * config.ManaPorNivel);

            bool estabaFullVida = jugador.TPlayer.statLife >= jugador.TPlayer.statLifeMax;
            bool estabaFullMana = jugador.TPlayer.statMana >= jugador.TPlayer.statManaMax;

            jugador.TPlayer.statLifeMax = jugador.TPlayer.statLifeMax2 = vidaTotal;
            if (estabaFullVida || jugador.TPlayer.statLife > vidaTotal)
                jugador.TPlayer.statLife = vidaTotal;

            jugador.TPlayer.statManaMax = jugador.TPlayer.statManaMax2 = manaTotal;
            if (estabaFullMana || jugador.TPlayer.statMana > manaTotal)
                jugador.TPlayer.statMana = manaTotal;

            jugador.SendData(PacketTypes.PlayerHp, "", jugador.Index);
            jugador.SendData(PacketTypes.PlayerMana, "", jugador.Index);
            NetMessage.SendData((int)PacketTypes.PlayerHp, -1, -1, null, jugador.Index);
            NetMessage.SendData((int)PacketTypes.PlayerMana, -1, -1, null, jugador.Index);
        }

        private void OnGameUpdate(EventArgs args)
        {
            if (++contadorTicks < 120) return; // Revisa cada 2 segundos
            contadorTicks = 0;

            foreach (var jugador in TShock.Players)
            {
                if (jugador == null || !jugador.Active) continue;
                var datos = ObtenerDatos(jugador);
                if (datos.Nivel <= 1) continue;

                int extra = datos.Nivel - 1;
                int vidaEsperada = datos.VidaBase + (extra * config.VidaPorNivel);
                int manaEsperado = datos.ManaBase + (extra * config.ManaPorNivel);

                if (jugador.TPlayer.statLifeMax != vidaEsperada || jugador.TPlayer.statManaMax != manaEsperado)
                    AplicarEstadisticas(jugador);
            }
        }

        private void OnNpcKilled(NpcKilledEventArgs args)
        {
            NPC npc = args.npc;
            if (npc == null || npc.friendly || npc.lifeMax <= 5 || (config.IgnorarEstatuas && npc.SpawnedFromStatue))
                return;

            int idxJugador = npc.lastInteraction;
            if (idxJugador < 0 || idxJugador >= Main.maxPlayers) return;

            TSPlayer? jugador = TShock.Players[idxJugador];
            if (jugador == null || !jugador.Active) return;

            long xp = Math.Max(1, (long)Math.Round(npc.lifeMax * config.FactorVidaXp));
            OtorgarXp(jugador, xp);
        }

        private void OtorgarXp(TSPlayer jugador, long xp)
        {
            var datos = ObtenerDatos(jugador);

            // Texto flotante de XP arriba del jugador por 0.75 segundos (45 ticks)
            MostrarTextoTemporal(jugador, $"+{xp} XP", new Color(80, 255, 120), 0f, 45);

            if (datos.Nivel >= config.NivelMaximo) return;

            datos.XpActual += xp;
            long req = ObtenerXpRequerida(datos.Nivel);
            bool subio = false;

            while (datos.XpActual >= req && datos.Nivel < config.NivelMaximo)
            {
                datos.XpActual -= req;
                datos.Nivel++;
                req = ObtenerXpRequerida(datos.Nivel);
                subio = true;

                // Texto flotante de Nivel arriba del jugador por 1 segundo (60 ticks)
                MostrarTextoTemporal(jugador, $"¡NIVEL {datos.Nivel}!", Color.Gold, -28f, 60);
            }

            if (datos.Nivel >= config.NivelMaximo) datos.XpActual = 0;

            if (subio)
            {
                jugador.TPlayer.statLife = jugador.TPlayer.statLifeMax;
                jugador.TPlayer.statMana = jugador.TPlayer.statManaMax;
                AplicarEstadisticas(jugador);
                GuardarDatos();
            }
        }

        private void MostrarTextoTemporal(TSPlayer jugador, string texto, Color color, float offsetY, int duracionTicks)
        {
            Vector2 pos = new Vector2(jugador.TPlayer.Center.X, jugador.TPlayer.Top.Y - 20f + offsetY);

            int idx = CombatText.NewText(new Rectangle((int)pos.X, (int)pos.Y, 1, 1), color, texto, false, false);
            if (idx >= 0 && idx < Main.combatText.Length)
                Main.combatText[idx].lifeTime = duracionTicks;

            NetMessage.SendData(
                (int)PacketTypes.CreateCombatTextExtended,
                -1, -1,
                Terraria.Localization.NetworkText.FromLiteral(texto),
                (int)color.PackedValue,
                pos.X, pos.Y
            );
        }

        private void ComandoNivel(CommandArgs args)
        {
            TSPlayer jugador = args.Player;
            AplicarEstadisticas(jugador);

            var datos = ObtenerDatos(jugador);
            int bonusVida = (datos.Nivel - 1) * config.VidaPorNivel;
            int bonusMana = (datos.Nivel - 1) * config.ManaPorNivel;

            string msg = datos.Nivel >= config.NivelMaximo
                ? $"Nivel: {datos.Nivel} (MÁX) | Bonus: +{bonusVida} Vida, +{bonusMana} Maná"
                : $"Nivel: {datos.Nivel}/{config.NivelMaximo} | XP: {datos.XpActual:N0}/{ObtenerXpRequerida(datos.Nivel):N0} | Bonus: +{bonusVida} Vida, +{bonusMana} Maná";

            jugador.SendInfoMessage(msg);
        }

        private void ComandoSetNivel(CommandArgs args)
        {
            if (args.Parameters.Count < 2 || !int.TryParse(args.Parameters[1], out int nuevoNivel))
            {
                args.Player.SendErrorMessage("Uso correcto: /setnivel <jugador> <nivel>");
                return;
            }

            var encontrados = TSPlayer.FindByNameOrID(args.Parameters[0]);
            if (encontrados.Count == 0)
            {
                args.Player.SendErrorMessage("Jugador no encontrado.");
                return;
            }

            TSPlayer objetivo = encontrados[0];
            nuevoNivel = Math.Clamp(nuevoNivel, 1, config.NivelMaximo);

            var datos = ObtenerDatos(objetivo);
            datos.Nivel = nuevoNivel;
            datos.XpActual = 0;

            AplicarEstadisticas(objetivo);
            objetivo.TPlayer.statLife = objetivo.TPlayer.statLifeMax;
            objetivo.TPlayer.statMana = objetivo.TPlayer.statManaMax;
            AplicarEstadisticas(objetivo);
            GuardarDatos();

            args.Player.SendSuccessMessage($"Nivel de {objetivo.Name} establecido en {nuevoNivel}.");
            MostrarTextoTemporal(objetivo, $"¡NIVEL {nuevoNivel}!", Color.Gold, -28f, 60);
        }
private void ComandoRecargar(CommandArgs args)
{
CargarConfiguracion();
args.Player.SendSuccessMessage("Configuración recargada desde niveles_config.json.");
}
private void CargarConfiguracion()
{
if (!File.Exists(RutaConfig))
{
config = new ConfiguracionNiveles();
File.WriteAllText(RutaConfig, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
return;
}
config = JsonSerializer.Deserialize(File.ReadAllText(RutaConfig)) ?? new();
}
private void CargarDatos()
{
if (File.Exists(RutaDatos))
baseDatos = JsonSerializer.Deserialize<Dictionary<string, DatosJugador>>(File.ReadAllText(RutaDatos)) ?? new();
}
private void GuardarDatos() =>
File.WriteAllText(RutaDatos, JsonSerializer.Serialize(baseDatos, new JsonSerializerOptions { WriteIndented = true }));
}
public class ConfiguracionNiveles
{
public int NivelMaximo { get; set; } = 250;
public double XpBase { get; set; } = 100.0;
public double MultiplicadorPorNivel { get; set; } = 1.40;
public double FactorVidaXp { get; set; } = 0.25;
public int VidaPorNivel { get; set; } = 5;
public int ManaPorNivel { get; set; } = 4;
public bool IgnorarEstatuas { get; set; } = true;
}
        private void CargarDatos()
        {
            if (File.Exists(RutaDatos))
                baseDatos = JsonSerializer.Deserialize<Dictionary<string, DatosJugador>>(File.ReadAllText(RutaDatos)) ?? new Dictionary<string, DatosJugador>();
        }
