using System.IO;
using System.Net.Http;
using System.Reflection;
using Yuyue.Reader;

namespace Yuyue.Core;

/// <summary>
/// Exception carrying a calm, user-ready localized message (or explicit upstream provider message)
/// that is safe to display directly in the UI via <see cref="UserErrorFormatter"/>.
/// Subclasses <see cref="InvalidOperationException"/> to stay compatible with existing catch blocks.
/// </summary>
public sealed class UserFacingException : InvalidOperationException
{
    public bool IsTransient { get; }

    public UserFacingException(string message, bool isTransient = false) : base(message)
    {
        IsTransient = isTransient;
    }

    public UserFacingException(string message, Exception? innerException, bool isTransient = false)
        : base(message, innerException)
    {
        IsTransient = isTransient;
    }
}

/// <summary>
/// Central formatter converting exceptions into calm, actionable user-facing copy.
/// Never leaks raw local/OS/SDK/COM/JSON/HTTP exception text or <c>CoreException.Io</c>/<c>Db</c> internals.
/// </summary>
public static class UserErrorFormatter
{
    public static string Format(Exception? ex, string fallback)
    {
        if (ex is null) return L10n.T(fallback);

        var root = Unwrap(ex);

        if (root is UserFacingException ufe && !string.IsNullOrWhiteSpace(ufe.Message))
            return L10n.T(ufe.Message);

        if (root is CompanionClient.HttpStatusException http && !string.IsNullOrWhiteSpace(http.Message))
            return L10n.T(http.Message);

        if (root is BudgetExceededException budget && !string.IsNullOrWhiteSpace(budget.Message))
            return L10n.T(budget.Message);

        if (root is CustomSoundException sound)
            return sound.UserMessage;

        if (root is SyncService.SyncDiagnosticException sync && !string.IsNullOrWhiteSpace(sync.Message))
            return L10n.T(sync.Message);

        if (root is WebView2InitException wv)
        {
            return wv.IsMissingRuntime
                ? L10n.T("未检测到系统阅读组件（Microsoft Edge WebView2），请先安装后重启语阅")
                : L10n.T("阅读页面加载失败，请点击「重试」或重启语阅");
        }

        if (root is CoreException ce)
            return FormatCoreException(ce);

        if (root is HttpRequestException)
            return L10n.T("网络连接失败，请检查网络或服务地址后重试");

        if (root is TaskCanceledException or TimeoutException)
            return L10n.T("请求超时，请稍后重试");

        if (root is OperationCanceledException)
            return L10n.T("操作已取消");

        if (root is UnauthorizedAccessException)
            return L10n.T("没有访问权限，请检查文件或文件夹权限后重试");

        if (root is InvalidDataException)
            return L10n.T("文件内容损坏或格式无效");

        if (root is IOException)
            return L10n.T("文件读写失败，请确认文件未被占用且磁盘空间充足");

        return L10n.T(fallback);
    }

    public static string FormatCoreException(CoreException ce) => ce switch
    {
        CoreException.Unsupported => L10n.T("不支持这种文件格式，目前支持 EPUB、PDF、MOBI、AZW3、TXT 和 MD"),
        CoreException.Protected => L10n.T("此书受 DRM 版权保护，暂无法打开"),
        CoreException.Empty => L10n.T("这个文件是空的，里面没有内容"),
        CoreException.TooLarge => L10n.T("文件体积过大，暂无法导入"),
        CoreException.PasswordProtected => L10n.T("此文件受密码保护，无法打开"),
        CoreException.PermissionDenied => L10n.T("没有权限读取该文件，请检查权限后重试"),
        CoreException.OutOfSpace => L10n.T("磁盘空间不足，请清理空间后重试"),
        CoreException.BadBook => L10n.T("无法读取此书，文件可能已损坏或格式不匹配"),
        CoreException.NotFound => L10n.T("找不到此书文件，可能已被移动或删除。请从书架移除后重新导入。"),
        CoreException.Io => L10n.T("读写文件失败，请确认文件未被占用或损坏后重试"),
        CoreException.Db => L10n.T("本地书库读写异常，请重启语阅后重试"),
        CoreException.Invalid inv => !string.IsNullOrWhiteSpace(inv.detail)
            ? inv.detail
            : L10n.T("文件格式或内容异常，无法处理"),
        _ => L10n.T("文件格式或内容异常，无法处理"),
    };

    private static Exception Unwrap(Exception ex)
    {
        var cur = ex;
        for (int depth = 0; depth < 8; depth++)
        {
            if (cur is AggregateException agg)
            {
                var flat = agg.Flatten();
                if (flat.InnerExceptions.Count == 1)
                {
                    cur = flat.InnerExceptions[0];
                    continue;
                }
                if (flat.InnerException is not null)
                {
                    cur = flat.InnerException;
                    continue;
                }
            }
            else if (cur is TargetInvocationException tie && tie.InnerException is not null)
            {
                cur = tie.InnerException;
                continue;
            }
            break;
        }
        return cur;
    }
}
