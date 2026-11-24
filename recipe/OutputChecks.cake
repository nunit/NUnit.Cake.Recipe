//////////////////////////////////////////////////////////////////////
// STATIC SYNTAX FOR EXPRESSING OUTPUT CHECKS
//////////////////////////////////////////////////////////////////////

//public static class StringConstraints
//{
//	private string _outputText;

//	public static bool Contains(this string output)
//	{
//		return new StringCOnt();
//	}

//	public OutputCheck(string outputText)
//	{
//		_outputText = outputText;
//	}

//	public bool Contains(string content)
//	{
//		return output.Contains(content);
//	}
//}

public static OutputContainsCheck Contains(string expectedText, int atleast = -1, int exactly = -1)
    => new OutputContainsCheck(expectedText, atleast, exactly);

public static OutputDoesNotContain DoesNotContain(string text) => new OutputDoesNotContain(text);

// OutputCheck is used to check content of redirected package test output
public abstract class OutputCheck
{
	protected string _expectedText;
    protected int _atleast;
    protected int _exactly;

	public OutputCheck(string expectedText, int atleast = -1, int exactly = -1)
	{
		_expectedText = expectedText;
        _atleast = atleast;
        _exactly = exactly;
	}

    public bool Matches(IEnumerable<string> output) => Matches(string.Join("\r\n", output));

    public abstract bool Matches(string output);

	public string Message { get; protected set; }
}

public class OutputContainsCheck : OutputCheck
{
    public OutputContainsCheck(string expectedText, int atleast = -1, int exactly = -1) : base(expectedText, atleast, exactly) { }

    public override bool Matches(string output)
    {
        int found = 0;

        int index = output.IndexOf(_expectedText);
        int textLength = _expectedText.Length;
        int outputLength = output.Length;
        while (index >= 0 && index < output.Length - textLength)
        {
            ++found;
            index += textLength;
            index = output.IndexOf(_expectedText, index);
        }

        var actual = $"{(found > 0 ? found : "none")}";

        // Check for exactly has to come first
        if (_exactly > 0)
        {
            if (found == _exactly)
                return true;
        
            var lines = _exactly > 1 ? $"{_exactly} lines" : "1 line";
            Message = $"   Expected: exactly {lines} containing {_expectedText} But found {actual}";
        }
        else
        {
            // Do an "at least" check defaulting to 1
            if (found >= Math.Max(_atleast, 1))
                return true;

            var lines = _atleast > 1 ? $"{_atleast} lines" : "1 line";
            Message = $"    Expected: at least {lines} containing {_expectedText} But found {actual}";
        }

        return false;
    }
}

public class OutputDoesNotContain : OutputCheck
{
    public OutputDoesNotContain(string expectedText) : base(expectedText) { }

    public override bool Matches(string output)
    {
        if (output.Contains(_expectedText))
        {
            Message = $"   Expected: no lines containing \"{_expectedText}\"   But at least one was found";
            return false;
        }

        return true;
    }
}
