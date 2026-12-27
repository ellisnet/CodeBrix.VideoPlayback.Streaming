using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>Answers requests as a test tells it to, and remembers what it was asked.</summary>
internal sealed class TestHandler : ILiveServerHandler
{
    public TestHandler(Func<LiveServerRequest, LiveServerReply> answer)
    {
        Answer = answer;
    }

    public Func<LiveServerRequest, LiveServerReply> Answer { get; set; }

    public ConcurrentQueue<LiveServerRequest> Requests { get; } = new ConcurrentQueue<LiveServerRequest>();

    public ValueTask<LiveServerReply> AnswerAsync(LiveServerRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        return ValueTask.FromResult(Answer(request));
    }
}
