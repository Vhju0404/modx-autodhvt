using System;
using System.Collections.Generic;
using Mod.Core;

namespace Mod.Dhvt
{
    public sealed class DhvtCombat
    {
        private static readonly int[] AttackPriority = { 17, 5, 11, 10, 4, 2, 1, 3, 0, 9, 18, 24 };
        private static readonly HashSet<int> NonAttack = new HashSet<int> { 6, 7, 8, 12, 13, 14, 19, 20, 21, 22, 23 };
        private static readonly HashSet<int> TargetSupport = new HashSet<int> { 20, 22, 23 };

        private const long NamekArmDelayMs = 500L;

        private readonly HashSet<int> _usedOnce = new HashSet<int>();
        private bool _chargingTtnl;
        private long _chargeStartMs;
        private long _lastChargeTickMs;
        private long _lastCastMs;
        private long _lastHitMs;
        private long _lastMoveMs;
        private long _lastBeanMs;
        private Skill _pendingNamekHealSkill;
        private long _pendingNamekHealFireAtMs;
        private int _pendingNamekHealMapId = -1;
        private long _lastNamekHealMs;

        public void ResetRound()
        {
            _usedOnce.Clear();
            _chargingTtnl = false;
            _chargeStartMs = 0;
            _lastChargeTickMs = 0;
            _lastCastMs = 0;
            _lastHitMs = 0;
            _lastMoveMs = 0;
            _pendingNamekHealSkill = null;
            _pendingNamekHealFireAtMs = 0;
            _pendingNamekHealMapId = -1;
        }

        public void MaybeEatBean(long nowMs)
        {
            if (GameOps.IsDead) return;
            if (GameOps.HpPercent >= 45 && GameOps.MpPercent >= 30) return;
            if (nowMs - _lastBeanMs < 2200L) return;
            if (GameOps.UseBean()) _lastBeanMs = nowMs;
        }

        public string StepFight(DhvtConfig cfg, long nowMs)
        {
            Char me = GameOps.Me;
            if (me == null) return "Chờ dữ liệu nhân vật";
            if (cfg.AutoEatBean) MaybeEatBean(nowMs);

            if (_chargingTtnl)
            {
                if ((GameOps.HpPercent >= 88 && GameOps.MpPercent >= 88) || nowMs - _chargeStartMs >= 4500L)
                {
                    Service.gI().skill_not_focus(3);
                    _chargingTtnl = false;
                    return "ĐHVT: xong Tái Tạo Năng Lượng";
                }
                if (nowMs - _lastChargeTickMs >= 900L)
                {
                    _lastChargeTickMs = nowMs;
                    Service.gI().skill_not_focus(2);
                }
                return "ĐHVT: đang gồng TTNL...";
            }

            // Namek tự Trị thương (7) 2 pha chuẩn TeaMobi v250 khi tụt HP/MP <= 70%
            if (TickNamekSelfHeal(me, nowMs, 70))
                return $"ĐHVT: Namek tự Trị thương (HP {GameOps.HpPercent}% · KI {GameOps.MpPercent}%)";

            Char opp = FindNearestOpponent(me);
            if (opp == null) return "Trên đài — chờ đối thủ...";

            if (nowMs - _lastHitMs < 420L)
                return $"Đang đánh {opp.cName} ({Pct(opp.cHP, opp.cHPFull)}% HP)";

            if (nowMs - _lastCastMs >= 680L && TrySupportSkill(me, opp, cfg, nowMs))
            {
                _lastCastMs = nowMs;
                _lastHitMs = nowMs;
                return $"Dùng chiêu hỗ trợ vào {opp.cName}";
            }

            Skill atk = PickAttackSkill(me);
            if (atk == null) return $"Đánh {opp.cName} — chờ hồi chiêu / KI";

            int rangeX = System.Math.Max(atk.dx, 48);
            int rangeY = System.Math.Max(atk.dy, 48);
            if (System.Math.Abs(me.cx - opp.cx) > rangeX || System.Math.Abs(me.cy - opp.cy) > rangeY)
            {
                if (nowMs - _lastMoveMs >= 420L)
                {
                    _lastMoveMs = nowMs;
                    GameOps.TeleportTo(opp.cx, opp.cy, snapFloor: false);
                }
                return $"Áp sát {opp.cName} ({opp.cx},{opp.cy})";
            }

            if (me.myskill != atk) GameScr.gI().doSelectSkill(atk, isShortcut: true);
            me.cdir = opp.cx >= me.cx ? 1 : -1;
            me.charFocus = opp;
            var vChar = new MyVector();
            vChar.addElement(opp);
            Service.gI().sendPlayerAttack(new MyVector(), vChar, -1);
            atk.lastTimeUseThisSkill = mSystem.currentTimeMillis();
            _lastHitMs = nowMs;
            return $"Đánh {opp.cName} ({Pct(opp.cHP, opp.cHPFull)}% HP)";
        }

        /// <summary>
        /// Namek (gender=1) tự buff Trị thương (skill 7) lên bản thân chuẩn 2 pha TeaMobi v250 (1-1 UpSmSkill3.cs):
        /// Pha 1: selectSkill(7) -> chờ 500ms. Pha 2: gửi đúng 4 byte charID trên cmd -60 (KHÔNG kèm byte cdir).
        /// Chạy được cả ở Map 52 (chờ giải) lẫn trên võ đài Map 51.
        /// </summary>
        public bool TickNamekSelfHeal(Char me, long nowMs, int thresholdPct)
        {
            if (me == null || me.cgender != 1 || GameOps.IsDead || Char.ischangingMap)
            {
                _pendingNamekHealSkill = null;
                _pendingNamekHealFireAtMs = 0;
                return false;
            }
            long gameNowMs = mSystem.currentTimeMillis();

            // Pha 2: đã selectSkill(7), chờ đủ 500ms rồi bắn đúng 4 byte cmd -60
            if (_pendingNamekHealSkill != null)
            {
                if (TileMap.mapID != _pendingNamekHealMapId)
                {
                    _pendingNamekHealSkill = null;
                    _pendingNamekHealFireAtMs = 0;
                    return false;
                }
                if (nowMs < _pendingNamekHealFireAtMs) return true;
                Skill armed = _pendingNamekHealSkill;
                _pendingNamekHealSkill = null;
                _pendingNamekHealFireAtMs = 0;
                return SendNamekSelfHeal4BytePacket(me, armed, nowMs, gameNowMs);
            }

            if (GameOps.HpPercent > thresholdPct && GameOps.MpPercent > thresholdPct) return false;
            Skill sk = FindSkill(me, 7);
            if (sk == null || !GameOps.IsSkillReady(sk)) return false;
            long effCd = System.Math.Max(1500L, sk.coolDown + 500L);
            if (_lastNamekHealMs > 0 && nowMs - _lastNamekHealMs < effCd) return false;

            if (me.myskill?.template?.id != 7)
            {
                me.myskill = sk;
                Service.gI().selectSkill(7);
                _pendingNamekHealSkill = sk;
                _pendingNamekHealFireAtMs = nowMs + NamekArmDelayMs;
                _pendingNamekHealMapId = TileMap.mapID;
                return true;
            }
            return SendNamekSelfHeal4BytePacket(me, sk, nowMs, gameNowMs);
        }

        private bool SendNamekSelfHeal4BytePacket(Char me, Skill sk, long nowMs, long gameNowMs)
        {
            Message msg = null;
            try
            {
                msg = new Message((sbyte)(-60));
                msg.writer().writeInt(me.charID);
                Session_ME.gI().sendMessage(msg);
            }
            catch
            {
                return false;
            }
            finally
            {
                msg?.cleanup();
            }
            sk.lastTimeUseThisSkill = gameNowMs;
            _lastNamekHealMs = nowMs;
            _lastCastMs = nowMs;
            _lastHitMs = nowMs;
            return true;
        }

        private bool TrySupportSkill(Char me, Char opp, DhvtConfig cfg, long nowMs)
        {
            for (int i = 0; i < cfg.SupportSkills.Count; i++)
            {
                int tid = cfg.SupportSkills[i];
                bool repeatable = tid == 13 || tid == 19 || tid == 21;
                if (!repeatable && _usedOnce.Contains(tid)) continue;

                Skill sk = FindSkill(me, tid);
                if (sk == null || !GameOps.IsSkillReady(sk)) continue;

                if (TargetSupport.Contains(tid))
                {
                    if (System.Math.Abs(me.cx - opp.cx) > System.Math.Max(sk.dx, 60)
                        || System.Math.Abs(me.cy - opp.cy) > System.Math.Max(sk.dy, 60))
                    {
                        if (nowMs - _lastMoveMs >= 420L)
                        {
                            _lastMoveMs = nowMs;
                            GameOps.TeleportTo(opp.cx, opp.cy, snapFloor: false);
                        }
                        return true;
                    }
                    if (me.myskill != sk) GameScr.gI().doSelectSkill(sk, isShortcut: true);
                    me.cdir = opp.cx >= me.cx ? 1 : -1;
                    var vChar = new MyVector();
                    vChar.addElement(opp);
                    Service.gI().sendPlayerAttack(new MyVector(), vChar, -1);
                    sk.lastTimeUseThisSkill = mSystem.currentTimeMillis();
                    _usedOnce.Add(tid);
                    return true;
                }

                if (tid == 8)
                {
                    if (GameOps.HpPercent >= 40 && GameOps.MpPercent >= 40) continue;
                    if (me.myskill != sk) GameScr.gI().doSelectSkill(sk, isShortcut: true);
                    Service.gI().skill_not_focus(1);
                    sk.lastTimeUseThisSkill = mSystem.currentTimeMillis();
                    _usedOnce.Add(8);
                    _chargingTtnl = true;
                    _chargeStartMs = nowMs;
                    _lastChargeTickMs = nowMs;
                    return true;
                }

                sbyte status = tid switch
                {
                    6 => (sbyte)0,
                    12 => (sbyte)8,
                    13 => (sbyte)6,
                    19 => (sbyte)9,
                    21 => (sbyte)10,
                    _ => (sbyte)-1
                };
                if (status >= 0)
                {
                    if (me.myskill != sk) GameScr.gI().doSelectSkill(sk, isShortcut: true);
                    Service.gI().skill_not_focus(status);
                    sk.lastTimeUseThisSkill = mSystem.currentTimeMillis();
                    if (!repeatable) _usedOnce.Add(tid);
                    return true;
                }
            }
            return false;
        }

        public static Char FindNearestOpponent(Char me)
        {
            if (me == null || GameScr.vCharInMap == null) return null;
            Char best = null;
            long bestD = long.MaxValue;
            for (int i = 0; i < GameScr.vCharInMap.size(); i++)
            {
                if (GameScr.vCharInMap.elementAt(i) is not Char c) continue;
                if (c == me || c.charID == me.charID || c.charID <= 0) continue;
                if (c.isDie || c.cHP <= 0 || c.statusMe == 14) continue;
                long d = (long)System.Math.Abs(me.cx - c.cx) + System.Math.Abs(me.cy - c.cy);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        private static Skill FindSkill(Char me, int tplId)
        {
            if (me?.vSkill == null) return null;
            for (int i = 0; i < me.vSkill.size(); i++)
            {
                if (me.vSkill.elementAt(i) is Skill s && s.template != null && s.template.id == tplId)
                    return s;
            }
            return null;
        }

        private static Skill PickAttackSkill(Char me)
        {
            for (int i = 0; i < AttackPriority.Length; i++)
            {
                Skill s = FindSkill(me, AttackPriority[i]);
                if (s != null && GameOps.IsSkillReady(s)) return s;
            }
            if (me?.vSkill == null) return null;
            for (int i = 0; i < me.vSkill.size(); i++)
            {
                if (me.vSkill.elementAt(i) is Skill s && s.template != null
                    && !NonAttack.Contains(s.template.id) && GameOps.IsSkillReady(s))
                    return s;
            }
            return null;
        }

        private static long Pct(long cur, long max) => max <= 0 ? 0 : System.Math.Clamp(cur * 100L / max, 0, 100);
    }
}
