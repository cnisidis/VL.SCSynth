namespace SCSynth;

/// <summary>Something went wrong between this program and scsynth: it did not start, did not answer or refused a command.</summary>
public class ScException : Exception
{
    /// <summary>Makes the exception with its message.</summary>
    public ScException(string message, Exception? inner = null) : base(message, inner) { }
}
