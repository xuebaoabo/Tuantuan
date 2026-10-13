using System;

namespace Tuantuan.HomeLink
{
    /// <summary>本机家园连接 v1 的有界请求。字段名是跨 .NET/Unity 的 JSON 契约；不包含任意脚本或文件操作。</summary>
    [Serializable]
    public sealed class HomeRequest
    {
        public int Version = 1;
        public string Id = "";
        public string Token = "";
        public string Session = "";
        public string Operation = "";
        public string ItemId = "";
        public string ExpectedVersion = "";
        public string Title = "";
        public string Text = "";
        public string Search = "";
        public string GroupId = "";
        public string Date = "";
        public string Time = "";
        public string Status = "";
        public string Language = "";
        public string TargetLanguage = "";
        public int Page;
        public int Priority;
        public int Repeat;
        public int Weekdays = 127;
        public bool Flag;
        public bool IncludeDeleted;
    }

    /// <summary>跨进程的显示记录。Version 用于避免覆盖另一界面的新编辑，不作为数据库模型。</summary>
    [Serializable]
    public sealed class HomeItem
    {
        public string Id = "";
        public string Title = "";
        public string Text = "";
        public string Status = "";
        public string GroupId = "";
        public string Version = "";
        public string Date = "";
        public string Time = "";
        public string Role = "";
        public int Priority;
        public int Repeat;
        public int Weekdays;
        public bool Flag;
        public bool Deleted;
    }

    /// <summary>真实业务结果或状态通知；不返回 API 密钥、数据库路径或凭据。</summary>
    [Serializable]
    public sealed class HomeReply
    {
        public int Version = 1;
        public string Id = "";
        public string Session = "";
        public string Operation = "";
        public bool Ok;
        public bool Busy;
        public bool DesktopPetVisible;
        public string Code = "";
        public string Message = "";
        public string ViewVersion = "";
        public string Text = "";
        public string Draft = "";
        public string Language = "";
        public string TargetLanguage = "";
        public string AppearanceId = "";
        public string CharacterId = "";
        public string ConnectionName = "";
        public string SpeechState = "";
        public string SpeechStatus = "";
        public long DataRevision;
        public int Total;
        public HomeItem Item = new HomeItem();
        public HomeItem[] Items = Array.Empty<HomeItem>();
        public HomeItem[] Groups = Array.Empty<HomeItem>();
    }
}
