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
        public override Version Version => new Version(1, 1, 0);
        public override string Author => "TuUsuario";
        public override string Description => "Sistema de niveles 1-250 (+40% XP/nivel) con +5 Vida y +4 Mana por nivel.";

        private const int NivelMaximo = 250;
        private const double XpBase = 100.0;        // XP para pasar de nivel 1 a 2
        private const double Multiplicador = 1.40;  // +40% de costo por nivel
        private const double FactorVidaXp = 0.25;   // 25% de la vida máxima del monstruo como XP

        private const int VidaPorNivel = 5;
        private const int ManaPorNivel = 4;

        private Dictionary<string, DatosJugador> baseDatos = new();
        private string RutaArchivo => Path.Combine(TShock.SavePath, "niveles_rpg.json");

        public SistemaNivelesPlugin(Main game) : base(game) { }

        public override void Initialize()
        {
            CargarDatos();

            ServerApi.Hooks.NpcStrike.Register(this, OnNpcStrike);
            ServerApi.Hooks.WorldSave.Register(this, OnWorldSave);
            ServerApi.Hooks.NetGreetPlayer.Register(this, OnGreetPlayer);
            PlayerHooks.PlayerPostLogin += OnPlayerLogin;

            Commands.ChatCommands.Add(new Command("niveles.usar", ComandoNivel, "nivel", "lvl"));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                GuardarDatos();
                ServerApi.Hooks.NpcStrike.Deregister(this, OnNpcStrike);
                ServerApi.Hooks.WorldSave.Deregister(this, OnWorldSave);
                ServerApi.Hooks.NetGreetPlayer.Deregister(this, OnGreetPlayer);
                PlayerHooks.PlayerPostLogin -= OnPlayerLogin;
            }
            base.Dispose(disposing);
        }

        private long ObtenerXpRequerida(int nivelActual)
        {
            if (nivelActual >= NivelMaximo) return 0;
            return (long)Math.Floor(XpBase * Math.Pow(Multiplicador, nivelActual - 1));
        }

        private DatosJugador ObtenerOCrearDatos(string cuenta)
        {
            if (!baseDatos.TryGetValue(cuenta, out var datos))
            {
                datos = new DatosJugador { Nivel = 1, XpActual = 0 };
                baseDatos[cuenta] = datos;
            }
            return datos;
        }

        // Aplica la vida y el maná extra correspondientes al nivel del jugador
        private void AplicarEstadisticas(TSPlayer jugador, DatosJugador datos)
        {
            if (jugador == null || jugador.TPlayer == null || !jugador.IsLoggedIn) return;

            int nivelesExtra = Math.Max(0, datos.Nivel - 1);
            int vidaExtra = nivelesExtra * VidaPorNivel;
            int manaExtra = nivelesExtra * ManaPorNivel;

            // Guarda la vida/maná base actual si aún no se registró o actualiza sobre la base
            if (datos.VidaBase == 0) datos.VidaBase = jugador.TPlayer.statLifeMax;
            if (datos.ManaBase == 0) datos.ManaBase = jugador.TPlayer.statManaMax;

            int nuevaVidaMax = datos.VidaBase + vidaExtra;
            int nuevoManaMax = datos.ManaBase + manaExtra;

            if (jugador.TPlayer.statLifeMax != nuevaVidaMax || jugador.TPlayer.statManaMax != nuevoManaMax)
            {
                jugador.TPlayer.statLifeMax = nuevaVidaMax;
                jugador.TPlayer.statLife = nuevaVidaMax;
                jugador.TPlayer.statManaMax = nuevoManaMax;
                jugador.TPlayer.statMana = nuevoManaMax;

                // Sincroniza los paquetes de vida y maná con el cliente
                NetMessage.SendData((int)PacketTypes.PlayerHp, -1, -1, null, jugador.Index);
                NetMessage.SendData((int)PacketTypes.PlayerMana, -1, -1, null, jugador.Index);
            }
        }

        private void OnPlayerLogin(PlayerPostLoginEventArgs args)
        {
            if (args.Player == null || !args.Player.IsLoggedIn) return;
            var datos = ObtenerOCrearDatos(args.Player.Account.Name);
            AplicarEstadisticas(args.Player, datos);
        }

        private void OnGreetPlayer(GreetPlayerEventArgs args)
        {
            var jugador = TShock.Players[args.Who];
            if (jugador != null && jugador.IsLoggedIn)
            {
                var datos = ObtenerOCrearDatos(jugador.Account.Name);
                AplicarEstadisticas(jugador, datos);
            }
        }

        private void OnNpcStrike(NpcStrikeEventArgs args)
        {
            if (args.Handled) return;

            NPC npc = args.Npc;
            Player tPlayer = args.Player;

            if (npc == null || !npc.active || npc.friendly || npc.lifeMax <= 5 || npc.SpawnedFromStatue)
                return;

            double danoReal = Main.CalculateDamageNPCsTake(args.Damage, npc.defense);
            if (args.Critical) danoReal *= 2.0;

            if (npc.life - danoReal <= 0)
            {
                TSPlayer jugador = TShock.Players[tPlayer.whoAmI];
                if (jugador == null || !jugador.IsLoggedIn) return;

                long xpGanada = Math.Max(1, (long)Math.Round(npc.lifeMax * FactorVidaXp));
                OtorgarExperiencia(jugador, xpGanada);
            }
        }

        private void OtorgarExperiencia(TSPlayer jugador, long cantidadXp)
        {
            var datos = ObtenerOCrearDatos(jugador.Account.Name);

            // Actualiza base por si el jugador usó cristales de vida/maná antes de subir
            int nivelesExtraPrevios = Math.Max(0, datos.Nivel - 1);
            datos.VidaBase = Math.Max(100, jugador.TPlayer.statLifeMax - (nivelesExtraPrevios * VidaPorNivel));
            datos.ManaBase = Math.Max(20, jugador.TPlayer.statManaMax - (nivelesExtraPrevios * ManaPorNivel));

            MostrarTextoArriba(jugador, $"+{cantidadXp} XP", new Color(80, 255, 120));

            if (datos.Nivel >= NivelMaximo) return;

            datos.XpActual += cantidadXp;
            long xpNecesaria = ObtenerXpRequerida(datos.Nivel);
            bool subioNivel = false;

            while (datos.XpActual >= xpNecesaria && datos.Nivel < NivelMaximo)
            {
                datos.XpActual -= xpNecesaria;
                datos.Nivel++;
                xpNecesaria = ObtenerXpRequerida(datos.Nivel);
                subioNivel = true;

                jugador.SendSuccessMessage($"¡Subiste al nivel {datos.Nivel}! (+{VidaPorNivel} Vida | +{ManaPorNivel} Maná)");
                MostrarTextoArriba(jugador, $"¡NIVEL {datos.Nivel}!", Color.Gold);
            }

            if (datos.Nivel >= NivelMaximo)
                datos.XpActual = 0;

            if (subioNivel)
                AplicarEstadisticas(jugador, datos);
        }

        private void MostrarTextoArriba(TSPlayer jugador, string texto, Color color)
        {
            Vector2 posicion = new Vector2(jugador.TPlayer.Center.X, jugador.TPlayer.Top.Y - 16f);
            NetMessage.SendData(
                (int)PacketTypes.CreateCombatTextExtended,
                -1,
                -1,
                Terraria.Localization.NetworkText.FromLiteral(texto),
                (int)color.PackedValue,
                posicion.X,
                posicion.Y
            );
        }

        private void ComandoNivel(CommandArgs args)
        {
            TSPlayer jugador = args.Player;
            if (!jugador.IsLoggedIn)
            {
                jugador.SendErrorMessage("Debes iniciar sesión (/login) para usar el sistema de niveles.");
                return;
            }

            var datos = ObtenerOCrearDatos(jugador.Account.Name);
            AplicarEstadisticas(jugador, datos);

            int bonusVida = (datos.Nivel - 1) * VidaPorNivel;
            int bonusMana = (datos.Nivel - 1) * ManaPorNivel;

            if (datos.Nivel >= NivelMaximo)
            {
                jugador.SendInfoMessage($"Nivel: {datos.Nivel} (MÁXIMO) | Bonus: +{bonusVida} Vida, +{bonusMana} Maná");
            }
            else
            {
                long requerida = ObtenerXpRequerida(datos.Nivel);
                jugador.SendInfoMessage($"Nivel: {datos.Nivel}/{NivelMaximo} | XP: {datos.XpActual:N0} / {requerida:N0} | Bonus: +{bonusVida} Vida, +{bonusMana} Maná");
            }
        }

        private void OnWorldSave(WorldSaveEventArgs args) => GuardarDatos();

        private void CargarDatos()
        {
            if (File.Exists(RutaArchivo))
            {
                string json = File.ReadAllText(RutaArchivo);
                baseDatos = JsonSerializer.Deserialize<Dictionary<string, DatosJugador>>(json) ?? new();
            }
        }

        private void GuardarDatos()
        {
            string json = JsonSerializer.Serialize(baseDatos, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(RutaArchivo, json);
        }
    }

    public class DatosJugador
    {
        public int Nivel { get; set; } = 1;
        public long XpActual { get; set; } = 0;
        public int VidaBase { get; set; } = 0;
        public int ManaBase { get; set; } = 0;
    }
}
