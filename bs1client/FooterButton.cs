namespace Bs1.AP.Client;

sealed class FooterButton
{
    public string Label { get; }
    public bool Primary { get; }
    public bool Enabled { get; }
    public Action Run { get; }

    public FooterButton(string label, bool primary, Action run, bool enabled = true)
    {
        Label = label;
        Primary = primary;
        Enabled = enabled;
        Run = run;
    }
}
