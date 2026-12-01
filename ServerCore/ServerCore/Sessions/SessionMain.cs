using ServerCore.Buffers;
using ServerCore.Sessions.Collections;
using ServerCore.Sessions.Managements;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace ServerCore.Sessions;

public abstract partial class Session
{
    protected volatile int _isDisconnected = 0;
    protected volatile int _refCount = 1;
    protected volatile int _isReleased = 0;
    protected volatile bool _isSending = false;
    volatile int _version = 0;

    ISessionManager? _sessionManager;
    protected ISessionManager? SessionManager => _sessionManager;

    Action<ISessionManager>? _onConnectCallback;
    Action<ISessionManager>? _onDisconnectCallback;

    public int Version => _version;

    public bool Disconnected => _isDisconnected == 1;

    protected object _lock = new();

    protected Socket? _socket;

    protected RecvBuffer _recvBuffer;
    protected SocketAsyncEventArgs _recvArgs = new();
    protected SocketAsyncEventArgs _sendArgs = new();

    protected SessionList<ArraySegment<byte>> _sendingList;
    protected SessionList<ArraySegment<byte>> _pendingList;
    protected SessionList<ArraySegment<byte>> _remainList;

    protected ConcurrentQueue<SendBuffer> _refBufferQueue;

    protected static LingerOption closeOption = new(true, 0);

    protected EndPoint? _remote;
    protected abstract int OnRecv(ArraySegment<byte> segment);

    protected virtual void OnConnect()
    {
        _onConnectCallback?.Invoke(_sessionManager!);
    }

    protected virtual void OnDisconnect()
    {
        _onDisconnectCallback?.Invoke(_sessionManager!);
    }

    internal Action? ReturnPool;

    public Session(int recvBufferSize = 1 << 16, int pendingListSize = 1024)
    {
        if (recvBufferSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(recvBufferSize), "Size must be greater than zero");
        if (pendingListSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(pendingListSize), "Size must be greater than zero");

        _recvBuffer = new(recvBufferSize);

        _sendingList = new(pendingListSize);
        _pendingList = new(pendingListSize);
        _remainList = new(pendingListSize);
        _refBufferQueue = new();

        _recvArgs.Completed += OnRecvComplete;
        _sendArgs.Completed += OnSendComplete;
    }

    internal virtual void Start(Socket socket, out int version, Action<ISessionManager>? sessionManagerInit = null, ISessionManager? sessionManager = null)
    {
        lock (_lock)
        {
            Reset();
            _socket = socket;

            if (TryHold() == false)
                throw new InvalidOperationException("세션 초기화 작업 실패");

            version = ++_version;
        }

        try
        {
            _sessionManager = sessionManager;

            sessionManagerInit?.Invoke(_sessionManager!);
            _remote = _socket.RemoteEndPoint!;
            OnConnect();
            RegisterRecv();
        }
        catch (Exception e)
        {
            Console.WriteLine("OnConnect Error");
            LogExceptionAndDisconnect(e);
        }
        finally
        {
            Release();
        }
    }

    internal bool TryConfigureSession<TSession, TState>(int version, TState state, Func<TSession, TState, bool> configure) where TSession : Session
    {
        if (TryHold() == false)
            return false;

        try
        {
            lock (_lock)
            {
                if (_version != version || _isDisconnected == 1)
                    return false;

                bool res = configure((TSession)this, state);

                return res;
            }
        }
        finally
        {
            Release();
        }
    }

    internal void RegisterOnConnect(Action<ISessionManager?>? callback, int version)
    {
        if (TryHold() == false)
            return;

        try
        {
            lock (_lock)
            {
                if (_version != version)
                    return;

                _onConnectCallback = callback;
            }
        }
        finally
        {
            Release();
        }
    }

    internal void RegisterOnDisconnect(Action<ISessionManager?>? callback, int version)
    {
        if (TryHold() == false)
            return;

        try
        {
            lock (_lock)
            {
                if (_version != version)
                    return;

                _onDisconnectCallback = callback;
            }
        }
        finally
        {
            Release();
        }
    }

    internal virtual void Disconnect(int version)
    {
        if (TryHold() == false)
            return;

        try
        {
            lock (_lock)
            {
                if (_version != version)
                    return;
            }

            Disconnect();
        }
        finally
        {
            Release();
        }
    }

    protected virtual void Disconnect()
    {
        if (Interlocked.Exchange(ref _isDisconnected, 1) == 1)
            return;
        try
        {
            _socket?.LingerState = closeOption;
            _socket?.Close();
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
        }
        _socket = null;
        Release();
    }

    protected virtual void LogExceptionAndDisconnect(object? log)
    {
        if (_isDisconnected == 0 && log != null)
            Console.WriteLine(log);
        Disconnect();
    }

    protected virtual bool TryHold()
    {
        while (true)
        {
            int refCount = _refCount;

            if (refCount == 0)
                return false;

            int prev = Interlocked.CompareExchange(ref _refCount, refCount + 1, refCount);

            if (prev == 0)
                return false;

            if (prev == refCount)
                return true;
        }
    }

    protected virtual void Release()
    {
        if (Interlocked.Decrement(ref _refCount) == 0 && Interlocked.Exchange(ref _isReleased, 1) == 0)
        {
            while (_refBufferQueue.TryDequeue(out SendBuffer? buffer) == true)
                buffer.Release();

            //try
            //{
            //    _socket!.LingerState = closeOption;
            //    _socket.Close();
            //}
            //catch(Exception e)
            //{
            //    Console.WriteLine(e);
            //}
            //_socket = null;

            try
            {
                OnDisconnect();
            }
            catch (Exception e)
            {
                Console.WriteLine("OnDisconnect Error");
                Console.WriteLine(e);
            }
            finally
            {
                _sessionManager = null;
                _onConnectCallback = null;
                _onDisconnectCallback = null;
                ReturnPool?.Invoke();
            }
        }
    }

    protected virtual void Reset()
    {
        _isDisconnected = 0;
        _refCount = 1;
        _isReleased = 0;
        _isSending = false;
        _remote = null;
        _recvBuffer.Reset();
        _sendingList.Clear();
        _pendingList.Clear();
        _remainList.Clear();
    }
}
