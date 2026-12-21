using System.Collections.Generic;

namespace ModKit
{
    /// <summary>Giao diện chuẩn cho mọi module tool/mod chạy trên nền NRO v250.</summary>
    public interface IModPlugin
    {
        string Name { get; }
        void OnInit(Win32Host host);
        void OnTick(int frameTick, long nowMs);
        void OnDrawHud(mGraphics g);
        bool OnChatCommand(string text);
        void OnDialog(string text);
        void OnServerInfo(string text);
        void OnCharChat(Char speaker, string text);
        void OnChatPopup(string text);
        void OnClientInput(string title, TField[] fields);
        void OnCaptchaImage(byte[] pngBytes, string challenge);
        void OnCaptchaExploded();
        void OnDisconnected(bool isMainSession);
        void OnMapLoaded(int mapId, int zoneId);
        void OnZoneListReceived();
        void OnShopReceived(sbyte shopType);
        bool OnItemRequest(sbyte itemAction, string info, sbyte where, sbyte index);
        void OnKyGuiPageReceived(sbyte tabIndex, int maxPage, int currPage);
        bool OnTradeInviteFilter(int playerId);
        void OnTradeEvent(sbyte action, int playerId, int friendMoney);
        bool OnPetInfoReceived(sbyte status);
        void OnTransportReceived(short maxTime, sbyte transportType);
        bool OnTeleportShipIntercept(int charId, sbyte shipType);
        void OnClanMessageReceived();
        void OnProgressText(sbyte id, string text, short timeSec);
        void OnPauseChanged(bool paused);
        void OnIpcCommand(string type, Dictionary<string, string> fields);
        void OnShutdown();
    }

    /// <summary>Lớp nền mặc định để plugin chỉ cần override đúng hook cần dùng.</summary>
    public abstract class ModPluginBase : IModPlugin
    {
        public abstract string Name { get; }
        public virtual void OnInit(Win32Host host) { }
        public virtual void OnTick(int frameTick, long nowMs) { }
        public virtual void OnDrawHud(mGraphics g) { }
        public virtual bool OnChatCommand(string text) => false;
        public virtual void OnDialog(string text) { }
        public virtual void OnServerInfo(string text) { }
        public virtual void OnCharChat(Char speaker, string text) { }
        public virtual void OnChatPopup(string text) { }
        public virtual void OnClientInput(string title, TField[] fields) { }
        public virtual void OnCaptchaImage(byte[] pngBytes, string challenge) { }
        public virtual void OnCaptchaExploded() { }
        public virtual void OnDisconnected(bool isMainSession) { }
        public virtual void OnMapLoaded(int mapId, int zoneId) { }
        public virtual void OnZoneListReceived() { }
        public virtual void OnShopReceived(sbyte shopType) { }
        public virtual bool OnItemRequest(sbyte itemAction, string info, sbyte where, sbyte index) => false;
        public virtual void OnKyGuiPageReceived(sbyte tabIndex, int maxPage, int currPage) { }
        public virtual bool OnTradeInviteFilter(int playerId) => false;
        public virtual void OnTradeEvent(sbyte action, int playerId, int friendMoney) { }
        public virtual bool OnPetInfoReceived(sbyte status) => false;
        public virtual void OnTransportReceived(short maxTime, sbyte transportType) { }
        public virtual bool OnTeleportShipIntercept(int charId, sbyte shipType) => false;
        public virtual void OnClanMessageReceived() { }
        public virtual void OnProgressText(sbyte id, string text, short timeSec) { }
        public virtual void OnPauseChanged(bool paused) { }
        public virtual void OnIpcCommand(string type, Dictionary<string, string> fields) { }
        public virtual void OnShutdown() { }
    }
}
