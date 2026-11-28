#if MODULE_BURST
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.TestTools;
using static UnionNestedTests;

public sealed class UnionBurstTests
{
    public enum Operation { HeaderCast, WrapperCast, ParentCast, VoidDispatch, ValueDispatch }

    [TestCase(Operation.HeaderCast)]
    [TestCase(Operation.WrapperCast)]
    [TestCase(Operation.ParentCast)]
    [TestCase(Operation.VoidDispatch)]
    [TestCase(Operation.ValueDispatch)]
    public void MatchingTagUsesVariantStorage(Operation operation)
        => Assert.That(Run(operation, ChildAState.TypeID), Is.EqualTo(1));

#if DEBUG
    [TestCase(Operation.HeaderCast, ChildBState.TypeID, nameof(ChildAState))]
    [TestCase(Operation.WrapperCast, ChildBState.TypeID, nameof(ChildAState))]
    [TestCase(Operation.ParentCast, PlainState.TypeID, nameof(ChildState))]
    [TestCase(Operation.HeaderCast, (RootState.TypeIDs)254, nameof(ChildAState))]
#endif
    [TestCase(Operation.VoidDispatch, PlainState.TypeID, nameof(ChildState))]
    [TestCase(Operation.VoidDispatch, (RootState.TypeIDs)255, nameof(ChildState))]
    [TestCase(Operation.ValueDispatch, (RootState.TypeIDs)255, nameof(ChildState))]
    public void InvalidTagStopsJob(Operation operation, RootState.TypeIDs tag, string expectedType)
    {
        LogAssert.Expect(LogType.Exception, new Regex($@"InvalidOperationException: [^\n]*\b{expectedType}\b[^\n]*\b{tag}\b"));
        Assert.That(Run(operation, tag), Is.EqualTo(-1));
    }

    [TestCase(PlainState.TypeID)]
    [TestCase(ChildAState.TypeID)]
    [TestCase(RootState.TypeIDs.Unset)]
    [TestCase((RootState.TypeIDs)242)]
    public void NestedTagFormatsUsingRootEnum(RootState.TypeIDs tag)
    {
        using var bytes = new NativeList<byte>(Allocator.TempJob);
        new FormatNestedTagJob { Tag = tag, Bytes = bytes }.Run();
        Assert.That(Encoding.UTF8.GetString(bytes.AsArray().ToArray()), Is.EqualTo(tag.ToString()));
    }

    [BurstCompile(CompileSynchronously = true)]
    struct FormatNestedTagJob : IJob
    {
        public RootState.TypeIDs Tag;
        public NativeList<byte> Bytes;

        public void Execute()
        {
            FailIfManaged();
            var child = new ChildState { Header = { TypeID = Tag } };
            var text = child.TypeID.ToFixedString();
            for (int i = 0; i < text.Length; i++)
                Bytes.Add(text[i]);
        }
    }

    [BurstDiscard]
    static void FailIfManaged() => Assert.Fail("The union test ran without Burst.");

    [SetUp]
    public void RequireBurst()
    {
        if (!BurstCompiler.IsEnabled)
            Assert.Ignore("Burst compilation is disabled.");
    }

    static int Run(Operation operation, RootState.TypeIDs tag)
    {
        using var result = new NativeArray<int>(1, Allocator.TempJob);
        new UnionJob { Operation = operation, Tag = tag, Result = result }.Run();
        return result[0];
    }

    [BurstCompile(CompileSynchronously = true)]
    struct UnionJob : IJob
    {
        public Operation Operation;
        public RootState.TypeIDs Tag;
        public NativeArray<int> Result;

        public void Execute()
        {
            FailIfManaged();
            Result[0] = -1;
            var state = default(ChildAState);
            state.Header.Header.TypeID = Tag;
            switch (Operation)
            {
                case Operation.HeaderCast:
                    state.Header.AsChildAState().A++;
                    break;
                case Operation.WrapperCast:
                    state.Header.Wrap().AsChildAState().A++;
                    break;
                case Operation.ParentCast:
                    state.Header.Header.AsChildState().Counter++;
                    break;
                case Operation.VoidDispatch:
                    state.Header.Run(0);
                    break;
                case Operation.ValueDispatch:
                    Result[0] = state.Header.Wrap().CanRun(0) ? 1 : 0;
                    return;
            }

            Result[0] = state.A + state.Header.Counter;
        }
    }
}
#endif
