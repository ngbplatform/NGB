namespace NGB.Communications.Messages;

public sealed record PushMessage(string Device, string Title, string Text, IReadOnlyDictionary<string, string> Data);
