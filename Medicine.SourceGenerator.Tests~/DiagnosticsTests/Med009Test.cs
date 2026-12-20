static class Med009Test
{
    public static readonly DiagnosticTest Case =
        new("MED009 when a cacheable GetComponent<T>() call has no Awake()", Run);

    static void Run()
        => DiagnosticTester.AssertEmitted(
            diagnosticId: "MED009",
            source: """
using UnityEngine;

sealed partial class Med009_NeedsAwakeForCaching : MonoBehaviour
{
    void Repro()
    {
        var value = GetComponent<Transform>();
        _ = value;
    }
}
"""
        );

    public static readonly DiagnosticTest ParenthesizedCase =
        new("MED009 when a cacheable GetComponent<T>() call goes through a parenthesized method group", RunParenthesized);

    static void RunParenthesized()
        => DiagnosticTester.AssertEmitted(
            diagnosticId: "MED009",
            source: """
using UnityEngine;

sealed partial class Med009_ParenthesizedCall : MonoBehaviour
{
    void Repro()
    {
        var value = (this.GetComponent<Transform>)();
        _ = value;
    }
}
"""
        );
}
