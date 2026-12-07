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
        public override Version Version => new Version(1, 6, 0);
        public override string Author => "TuUsuario";
        public override string Description => "Niveles 1-250 con texto flotante, stats sin SSC y JSON.";

        private ConfigNiveles cfg = new ConfigNiveles();
        private Dictionary<string, DatosJugador> db = new Dictionary<string, DatosJugador>();
        private int ticks = 0;

        private string RutaCfg => Path.Combine(TShock.SavePath, "niveles_config.json");
        private string RutaDb => Path.Combine(TShock.SavePath, "niveles_rpg.json");

        public SistemaNivelesPlugin(Main game) : base(game) { }

        public override void Initialize()
        {
            CargarCfg();
            if (File.Exists(RutaDb))
                db = JsonSerializer.Deserialize<Dictionary<string, DatosJugador>>(File.ReadAllText(RutaDb)) ?? new Dictionary<string, DatosJugador>();

            ServerApi.Hooks.NpcKilled.Register(this, OnNpcKilled);
            ServerApi.Hooks.GameUpdate.Register(this, OnUpdate);
            ServerApi.Hooks.WorldSave.Register(this, _ => GuardarDb());
            ServerApi.Hooks.NetGreetPlayer.Register(this, a => AplicarStats(TShock.Players[a.Who]));
            PlayerHooks.PlayerPostLogin += a => AplicarStats(a.Player);

            Commands.ChatCommands.Add(new Command("niveles.usar", CmdNivel, "nivel", "lvl"));
            Commands.ChatCommands.Add(new Command("niveles.admin", CmdSetNivel, "setnivel"));
            Commands.ChatCommands.Add(new Command("niveles.admin", a => { CargarCfg(); a.Player.SendSuccessMessage("JSON recargado."); }, "nivelreload"));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                GuardarDb();
                ServerApi.Hooks.NpcKilled.Deregister(this, OnNpcKilled);
                ServerApi.Hooks.GameUpdate.Deregister(this, OnUpdate);
            }
            base.Dispose(disposing);
        }

        private long XpReq(int lvl) => lvl >= cfg.NivelMaximo ? 0 : (long)Math.Floor(cfg.XpBase * Math.Pow(cfg.MultiplicadorPorNivel, lvl - 1));

        private DatosJugador GetDatos(TSPlayer p)
        {
            string k = p.IsLoggedIn ? p.Account.Name : p.Name;
            if (!db.TryGetValue(k, out var d)) db[k] = d = new DatosJugador();
            return d;
        }

        private void AplicarStats(TSPlayer? p)
        {
            if (p == null || p.TPlayer == null || !p.Active) return;
            var d = GetDatos(p);
            int extra = Math.Max(0, d.Nivel - 1);

            int vBase = p.TPlayer.statLifeMax - (extra * cfg.VidaPorNivel);
            int mBase = p.TPlayer.statManaMax - (extra * cfg.ManaPorNivel);
            if (vBase >= 100) d.VidaBase = vBase;
            if (mBase >= 20) d.ManaBase = mBase;

            int vTot = d.VidaBase + (extra * cfg.VidaPorNivel);
            int mTot = d.ManaBase + (extra * cfg.ManaPorNivel);

            p.TPlayer.statLifeMax = p.TPlayer.statLifeMax2 = vTot;
            if (p.TPlayer.statLife > vTot) p.TPlayer.statLife = vTot;

            p.TPlayer.statManaMax = p.TPlayer.statManaMax2 = mTot;
            if (p.TPlayer.statMana > mTot) p.TPlayer.statMana = mTot;

            p.SendData(PacketTypes.PlayerHp, "", p.Index);
            p.SendData(PacketTypes.PlayerMana, "", p.Index);
            NetMessage.SendData((int)PacketTypes.PlayerHp, -1, -1, null, p.Index);
            NetMessage.SendData((int)PacketTypes.PlayerMana, -1, -1, null, p.Index);
        }

        private void OnUpdate(EventArgs args)
        {
            if (++ticks < 120) return;
            ticks = 0;
            foreach (var p in TShock.Players)
            {
                if (p == null || !p.Active) continue;
                var d = GetDatos(p);
                if (d.Nivel > 1 && (p.TPlayer.statLifeMax != d.VidaBase + (d.Nivel - 1) * cfg.VidaPorNivel))
                    AplicarStats(p);
            }
        }

        private void OnNpcKilled(NpcKilledEventArgs args)
        {
            NPC n = args.npc;
            if (n == null || n.friendly || n.lifeMax <= 5 || (cfg.IgnorarEstatuas && n.SpawnedFromStatue)) return;
            if (n.lastInteraction < 0 || n.lastInteraction >= Main.maxPlayers) return;

            TSPlayer? p = TShock.Players[n.lastInteraction];
            if (p == null || !p.Active) return;

            long xp = Math.Max(1, (long)Math.Round(n.lifeMax * cfg.FactorVidaXp));
            var d = GetDatos(p);
            Texto(p, $"+{xp} XP", new Color(80, 255, 120), 0f, 45);

            if (d.Nivel >= cfg.NivelMaximo) return;
            d.XpActual += xp;
            bool subio = false;

            while (d.XpActual >= XpReq(d.Nivel) && d.Nivel < cfg.NivelMaximo)
            {
                d.XpActual -= XpReq(d.Nivel);
                d.Nivel++;
                subio = true;
                Texto(p, $"¡NIVEL {d.Nivel}!", Color.Gold, -28f, 60);
            }

            if (d.Nivel >= cfg.NivelMaximo) d.XpActual = 0;
            if (subio)
            {
                AplicarStats(p);
                p.TPlayer.statLife = p.TPlayer.statLifeMax;
                p.TPlayer.statMana = p.TPlayer.statManaMax;
                AplicarStats(p);
                GuardarDb();
            }
        }

        private void Texto(TSPlayer p, string txt, Color c, float offY, int dur)
        {
            Vector2 pos = new Vector2(p.TPlayer.Center.X, p.TPlayer.Top.Y - 20f + offY);
            int idx = CombatText.NewText(new Rectangle((int)pos.X, (int)pos.Y, 1, 1), c, txt, false, false);
            if (idx >= 0 && idx < Main.combatText.Length) Main.combatText[idx].lifeTime = dur;
            NetMessage.SendData((int)PacketTypes.CreateCombatTextExtended, -1, -1, Terraria.Localization.NetworkText.FromLiteral(txt), (int)c.PackedValue, pos.X, pos.Y);
        }

        private void CmdNivel(CommandArgs a)
        {
            AplicarStats(a.Player);
            var d = GetDatos(a.Player);
            int bV = (d.Nivel - 1) * cfg.VidaPorNivel, bM = (d.Nivel - 1) * cfg.ManaPorNivel;
            a.Player.SendInfoMessage(d.Nivel >= cfg.NivelMaximo
                ? $"Nivel: {d.Nivel} (MÁX) | +{bV} Vida, +{bM} Maná"
                : $"Nivel: {d.Nivel}/{cfg.NivelMaximo} | XP: {d.XpActual:N0}/{XpReq(d.Nivel):N0} | +{bV} Vida, +{bM} Maná");
        }

        private void CmdSetNivel(CommandArgs a)
        {
            if (a.Parameters.Count < 2 || !int.TryParse(a.Parameters[1], out int lvl)) { a.Player.SendErrorMessage("Uso: /setnivel <jugador> <nivel>"); return; }
            var found = TSPlayer.FindByNameOrID(a.Parameters[0]);
            if (found.Count == 0) { a.Player.SendErrorMessage("Jugador no encontrado."); return; }

            var obj = found[0];
            var d = GetDatos(obj);
            d.Nivel = Math.Clamp(lvl, 1, cfg.NivelMaximo);
            d.XpActual = 0;

            AplicarStats(obj);
            obj.TPlayer.statLife = obj.TPlayer.statLifeMax;
            obj.TPlayer.statMana = obj.TPlayer.statManaMax;
            AplicarStats(obj);
            GuardarDb();

            a.Player.SendSuccessMessage($"Nivel de {obj.Name} -> {d.Nivel}.");
            Texto(obj, $"¡NIVEL {d.Nivel}!", Color.Gold, -28f, 60);
        }

        private void CargarCfg()
        {
            if (!File.Exists(RutaCfg)) { File.WriteAllText(RutaCfg, JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true })); return; }
            cfg = JsonSerializer.Deserialize<ConfigNiveles>(File.ReadAllText(RutaCfg)) ?? new ConfigNiveles();
        }

        private void GuardarDb() => File.WriteAllText(RutaDb, JsonSerializer.Serialize(db, new JsonSerializerOptions { WriteIndented = true }));
    }

    public class ConfigNiveles
    {
        public int NivelMaximo { get; set; } = 250;
        public double XpBase { get; set; } = 100.0;
        public double MultiplicadorPorNivel { get; set; } = 1.40;
        public double FactorVidaXp { get; set; } = 0.25;
        public int VidaPorNivel { get; set; } = 5;
        public int ManaPorNivel { get; set; } = 4;
        public bool IgnorarEstatuas { get; set; } = true;
    }

    public class DatosJugador
    {
        public int Nivel { get; set; } = 1;
        public long XpActual { get; set; } = 0;
        public int VidaBase { get; set; } = 100;
        public int ManaBase { get; set; } = 20;
    }
}
