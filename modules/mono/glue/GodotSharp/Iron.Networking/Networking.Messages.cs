// Ported from Facepunch s&box (MIT, Copyright (c) 2025 Facepunch Studios Ltd):
//   engine/Sandbox.Engine/Systems/Networking/System/NetworkSystem.Message.cs (AddHandler<T> for plain and async
//   handlers, handler signature (message, source, request id))
// Adapted to Iron Engine: handlers are public and registered on Networking for every session instead of per network
// system, and request handlers answer through their return value.

using System.Reflection;

namespace Iron.Networking;

public static partial class Networking
{
    /// <summary>
    /// Seconds a <see cref="Connection.SendRequest{T}(T)"/> waits for its response before failing with a
    /// <see cref="TimeoutException"/>. 0 or less waits until the target leaves or the session ends. Default 30.
    /// </summary>
    public static double RequestTimeout { get; set; } = 30;

    /// <summary>
    /// Make <typeparamref name="T"/> known as a message type, so it can be received before anything on this machine
    /// sent it or registered a handler for it (for example as the response of an untyped
    /// <see cref="Connection.SendRequest{T}(T)"/>). Types declared in assemblies built with the Iron SDK are found
    /// automatically.
    /// </summary>
    public static void RegisterMessageType<T>() => NetworkMessages.Get(typeof(T));

    /// <summary>
    /// Handle messages of type <typeparamref name="T"/> sent with <see cref="Connection.SendMessage{T}(T)"/> or
    /// <see cref="Connection.SendRequest{T}(T)"/>. The handler receives the message, the connection that sent it and
    /// the request id (<see cref="Guid.Empty"/> for plain messages); answer a request with
    /// <see cref="Connection.SendResponse{T}(Guid, T)"/>. Dispose the result to remove the handler.
    /// </summary>
    /// <remarks>
    /// <typeparamref name="T"/> is encoded with <see cref="NetSerializers"/> when it supports the type, otherwise
    /// through its public fields and settable properties, which must all be supported types.
    /// </remarks>
    public static IDisposable AddMessageHandler<T>(Action<T, Connection, Guid> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return NetworkMessages.AddHandler(typeof(T), new Handler(handler.Method, (message, source, request) => handler((T)message, source, request)).Invoke);
    }

    /// <summary>Handle messages of type <typeparamref name="T"/>. See <see cref="AddMessageHandler{T}(Action{T, Connection, Guid})"/>.</summary>
    public static IDisposable AddMessageHandler<T>(Action<T, Connection> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return NetworkMessages.AddHandler(typeof(T), new Handler(handler.Method, (message, source, _) => handler((T)message, source)).Invoke);
    }

    /// <summary>
    /// Answer requests of type <typeparamref name="TRequest"/>: the returned value is sent back to the requesting
    /// connection. Plain messages of the same type also run the handler, and its result is dropped.
    /// </summary>
    public static IDisposable AddRequestHandler<TRequest, TResponse>(Func<TRequest, Connection, TResponse> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        NetworkMessages.Get(typeof(TResponse));
        return NetworkMessages.AddHandler(typeof(TRequest), new Handler(handler.Method, (message, source, request) =>
        {
            var response = handler((TRequest)message, source);
            if (request != Guid.Empty)
                Respond(source, request, response);
        }).Invoke);
    }

    /// <summary>
    /// Answer requests of type <typeparamref name="TRequest"/> asynchronously: the response is sent when the task
    /// completes. A faulted task sends nothing, so the requester times out.
    /// </summary>
    public static IDisposable AddRequestHandler<TRequest, TResponse>(Func<TRequest, Connection, Task<TResponse>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        NetworkMessages.Get(typeof(TResponse));
        return NetworkMessages.AddHandler(typeof(TRequest), new Handler(handler.Method, (message, source, request) =>
        {
            var task = handler((TRequest)message, source);
            if (request == Guid.Empty)
                return;
            if (task.IsCompletedSuccessfully)
            {
                Respond(source, request, task.Result);
                return;
            }
            var system = source.System;
            task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully && t.Result is { } result)
                    system?.QueueResponse(source.Id, request, result);
                else if (t.Exception != null)
                    system?.World.Log($"Request handler for {typeof(TRequest).Name} failed: {t.Exception.InnerException}", false);
            }, TaskScheduler.Default);
        }).Invoke);
    }

    private static void Respond<TResponse>(Connection source, Guid request, TResponse response)
    {
        if (response is null)
            throw new InvalidOperationException($"A request handler returned a null {typeof(TResponse).Name}; requests need a response value.");
        source.SendResponse(request, response);
    }

    /// <summary>Wraps a user handler and remembers its assembly, so unloading that assembly removes it.</summary>
    private sealed class Handler(MethodInfo user, Action<object, Connection, Guid> invoke) : NetworkMessages.IHandlerOrigin
    {
        public Assembly? Origin => user.DeclaringType?.Assembly;

        public void Invoke(object message, Connection source, Guid request) => invoke(message, source, request);
    }
}
