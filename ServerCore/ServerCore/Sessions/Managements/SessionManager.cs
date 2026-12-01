using ServerCore.Buffers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace ServerCore.Sessions.Managements
{
    public abstract class SessionManager<S> where S : Session, new()
    {
        readonly S _session;
        readonly long _sessionId;
        public long SessionId => _sessionId;
        int _version = -1;
        bool _started = false;

        public SessionManager(S session)
        {
            if (session == null)
                throw new ArgumentException(nameof(session));

            _sessionId = SessionIdGenerator.Next();

            _session = session;
        }

        internal void Start(Socket socket)
        {
            if (socket == null)
                throw new ArgumentNullException(nameof(socket));

            if (_started == true)
                throw new InvalidOperationException("이미 시작한 SessionManager는 다시 시작할 수 없습니다.");
            _started = true;

            _session.Start(socket, out _version);
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            ArraySegment<byte> segment = SendBufferHandler.Open(data.Length);

            data.CopyTo(segment);

            SendBufferWrapper wrapper = SendBufferHandler.Close(data.Length);

            Send(wrapper);
        }

        public void Send(string data)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));
            ArraySegment<byte> segment = SendBufferHandler.Open(Encoding.UTF8.GetMaxByteCount(data.Length));

            int len = Encoding.UTF8.GetBytes(data, segment);

            SendBufferWrapper wrapper = SendBufferHandler.Close(len);

            Send(wrapper);
        }

        public void Send<ST>(ST data) where ST : unmanaged
        {
            int size;

            unsafe
            {
                size = sizeof(ST);
            }

            ArraySegment<byte> segment = SendBufferHandler.Open(size);

#if NET10_0
            MemoryMarshal.Write(segment, in data);
#elif NETSTANDARD2_1
            MemoryMarshal.Write(segment, ref data);
#endif

            SendBufferWrapper wrapper = SendBufferHandler.Close(size);

            Send(wrapper);
        }

        public void Send(SendBufferWrapper wrapper)
        {
            _session.Send(wrapper, _version);
        }

        public virtual void Disconnect()
        {
            if (_started == false)
                throw new InvalidOperationException("시작하지 않은 SessionManager는 연결을 해제할 수 없습니다.");

            _session.Disconnect(_version);
        }

        public abstract int OnRecv(ArraySegment<byte> segment);
    }
}
