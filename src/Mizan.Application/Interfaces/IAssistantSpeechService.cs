namespace Mizan.Application.Interfaces;

/// <summary>نطق صوتي من السيرفر مع سقف يومي وكاش. بيرجع WAV.</summary>
public interface IAssistantSpeechService
{
    Task<byte[]> SpeakAsync(Guid userId, string text, CancellationToken cancellationToken = default);
}
