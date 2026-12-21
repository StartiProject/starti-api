namespace StartTI.Api.Auth;

/// <summary>
/// O app nativo se identifica com <c>X-StartTI-Client: native</c>. O cabeçalho não dá privilégio nenhum: só faz o
/// token de renovação viajar no corpo em vez do cookie (ADR 0015).
/// </summary>
internal static class NativeClient
{
    public const string HeaderName = "X-StartTI-Client";
    public const string NativeValue = "native";

    public static bool IsNative(HttpRequest request) =>
        string.Equals(request.Headers[HeaderName], NativeValue, StringComparison.OrdinalIgnoreCase);
}
