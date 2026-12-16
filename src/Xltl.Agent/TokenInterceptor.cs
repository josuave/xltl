using System.Security.Cryptography;
using System.Text;
using Grpc.Core;
using Grpc.Core.Interceptors;

namespace Xltl.Agent;

/// <summary>Rejects calls that do not carry the per-sandbox token. The agent can run commands and write files, so it must not be open.</summary>
public sealed class TokenInterceptor(AgentToken token, AgentStatus status) : Interceptor
{
    public const string Header = "x-xltl-token"; // keep in sync with GrpcAgentConnection.TokenHeader

    public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
    {
        var supplied = context.RequestHeaders.GetValue(Header);
        if (supplied is null || !token.Matches(supplied))
        {
            status.RecordRejected();
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Missing or invalid xltl token."));
        }
        status.RecordCall();
        return continuation(request, context);
    }
}

public sealed class AgentToken(string value)
{
    private readonly byte[] _expected = Encoding.UTF8.GetBytes(value);

    public bool Matches(string supplied) =>
        CryptographicOperations.FixedTimeEquals(_expected, Encoding.UTF8.GetBytes(supplied));
}
