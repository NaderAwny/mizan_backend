namespace Mizan.Core.Exceptions;

/// <summary>تجاوز سقف استخدام يومي/دوري (مثال: سقف النطق الصوتي اليومي).</summary>
public class TooManyRequestsException : Exception
{
    public TooManyRequestsException(string message) : base(message)
    {
    }
}
