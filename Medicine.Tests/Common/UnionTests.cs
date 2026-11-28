using System;
using System.Runtime.InteropServices;
using Medicine;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;

public partial class UnionTests
{
    public readonly struct Result
    {
        public Result(int value) => Value = value;
        public int Value { get; }
    }

    [UnionHeader]
    public partial struct Shape
    {
        public interface Interface
        {
            int Sides { get; }
            int Perimeter(int scale);
            bool TryGetScaledPerimeter(in int scale, out int perimeter);
            Result GetResult(int x);
        }

        public TypeIDs TypeID;
        public int Generation { get; set; }
        public int GetOnly => 101;
        public int PublicGetPrivateSet { get; private set; }
        public int PrivateGetPublicSet { private get; set; }

        int setOnlyValue;
        public int SetOnly { set => setOnlyValue = value; }

        public readonly int ReadSetOnly()
            => setOnlyValue;

        public readonly int ReadPrivateGetPublicSet()
            => PrivateGetPublicSet;

        public void SetPublicGetPrivateSet(int value)
            => PublicGetPrivateSet = value;
    }

    [Union(1)]
    public partial struct Triangle : Shape.Interface
    {
        public Shape Header;

        public int Sides => 3;

        int Shape.Interface.Perimeter(int scale)
            => 3 * scale;

        bool Shape.Interface.TryGetScaledPerimeter(in int scale, out int perimeter)
        {
            perimeter = 3 * scale;
            return true;
        }

        Result Shape.Interface.GetResult(int x)
            => new(x + 3);
    }

    [Union(2)]
    public partial struct Square : Shape.Interface
    {
        public Shape Header;

        public int Sides => 4;
        public int Perimeter(int scale) => 4 * scale;

        public bool TryGetScaledPerimeter(in int scale, out int perimeter)
        {
            perimeter = 4 * scale;
            return true;
        }

        public Result GetResult(int x)
            => new(x + 4);
    }

    [UnionHeader]
    public partial struct HeaderWithoutDerived
    {
        public interface Interface
        {
            int Execute();
        }

        public TypeIDs TypeID;
    }

    [UnionHeader]
    public partial struct CompactShape
    {
        public interface Interface
        {
            byte Value { get; }
        }

        public TypeIDs TypeID;
        public byte Payload;
    }

    [Union(1)]
    public partial struct CompactShapeA : CompactShape.Interface
    {
        public CompactShape Header;
        public byte Value => Header.Payload;
    }

    [Union(2)]
    public partial struct ΙσοσκελέςΤρίγωνο : CompactShape.Interface
    {
        public CompactShape Header;
        public byte Value => Header.Payload;
    }

    [Test]
    public void TagFormattingPreservesLongUtf8Names()
    {
        var tag = ΙσοσκελέςΤρίγωνο.TypeID;
        Assert.That(tag.ToFixedString().ToString(), Is.EqualTo(nameof(ΙσοσκελέςΤρίγωνο)));
    }

    [Test]
    public void GeneratedTypesAndMembersExist()
    {
        _ = typeof(Shape.TypeIDs);
        _ = typeof(ShapeExtensions);

        Assert.That(default(Shape).TypeName, Is.EqualTo("Undefined (TypeID=0)"));
        Assert.That((int)Shape.TypeIDs.Unset, Is.EqualTo(0));
        Assert.That((int)Shape.TypeIDs.Triangle, Is.EqualTo(1));
        Assert.That((int)Shape.TypeIDs.Square, Is.EqualTo(2));
    }

    [Test]
    public void CallsWork_ForExplicitAndPublicImplementations()
    {
        // explicit
        {
            var triangle = new Triangle { Header = { TypeID = Shape.TypeIDs.Triangle } };
            ref var shape = ref triangle.Header;

            Assert.That(shape.Sides(), Is.EqualTo(3));
            Assert.That(shape.Perimeter(2), Is.EqualTo(6));

            Assert.That(shape.TryGetScaledPerimeter(3, out var perimeter), Is.True);
            Assert.That(perimeter, Is.EqualTo(9));

            Assert.That(shape.GetResult(10).Value, Is.EqualTo(13));
        }

        // implicit
        {
            var square = new Square { Header = { TypeID = Shape.TypeIDs.Square } };
            ref var shape = ref square.Header;

            Assert.That(shape.Sides(), Is.EqualTo(4));
            Assert.That(shape.Perimeter(2), Is.EqualTo(8));

            Assert.That(shape.TryGetScaledPerimeter(3, out var perimeter), Is.True);
            Assert.That(perimeter, Is.EqualTo(12));

            Assert.That(shape.GetResult(10).Value, Is.EqualTo(14));
        }
    }

    [Test]
    public void AsDerivedAccessors_ReturnDerivedForMatchingTypeId()
    {
        var triangle = new Triangle { Header = { TypeID = Shape.TypeIDs.Triangle } };
        ref var shape = ref triangle.Header;
        ref var asTriangle = ref shape.AsTriangle();

        Assert.That(asTriangle.Sides, Is.EqualTo(3));
    }

#if DEBUG
    [TestCase(false)]
    [TestCase(true)]
    public void AsDerivedAccessors_ThrowUnexpectedTypeExceptionOnMismatch(bool fromWrapper)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            var square = new Square { Header = { TypeID = Shape.TypeIDs.Square } };
            if (fromWrapper)
                square.Wrap().AsTriangle();
            else
                square.Header.AsTriangle();
        });

        Assert.That(ex!.Message, Does.Contain("expected Triangle"));
        Assert.That(ex.Message, Does.Contain("got Square"));
    }
#endif

    [Test]
    public void TypeNameAndSizeInBytes_UnsetAndUnknown()
    {
        var shape = default(Shape);

        Assert.That(shape.TypeName, Is.EqualTo("Undefined (TypeID=0)"));
        Assert.That(shape.SizeInBytes, Is.EqualTo(-1));

        shape.TypeID = (Shape.TypeIDs)200;
        Assert.That(shape.TypeName, Is.EqualTo("Unknown (TypeID=200)"));
        Assert.That(shape.SizeInBytes, Is.EqualTo(-1));
    }

    [Test]
    public void UnknownTypeId_ThrowsOnDispatchWithOutParameter()
    {
        var shape = new Shape
        {
            TypeID = (Shape.TypeIDs)200,
        };

        var ex = Assert.Throws<InvalidOperationException>(() => shape.TryGetScaledPerimeter(2, out _));
        Assert.That(ex!.Message, Does.Contain(shape.TypeID.ToString()));
    }

    [Test]
    public void HeaderWithoutDerived_GeneratesAndCompiles()
    {
        _ = typeof(HeaderWithoutDerived.TypeIDs);
        _ = typeof(HeaderWithoutDerivedExtensions);

        var state = default(HeaderWithoutDerived);

        Assert.That((int)HeaderWithoutDerived.TypeIDs.Unset, Is.EqualTo(0));
        Assert.That(Enum.GetNames(typeof(HeaderWithoutDerived.TypeIDs)), Is.EqualTo(new[] { "Unset" }));
        Assert.That(state.TypeName, Is.EqualTo("Undefined (TypeID=0)"));
        Assert.That(state.SizeInBytes, Is.EqualTo(-1));
    }

    [Test]
    public void HeaderWithoutDerived_DispatchThrowsForUnsetAndUnknownTypeIds()
    {
        var state = default(HeaderWithoutDerived);
        var unsetEx = Assert.Throws<InvalidOperationException>(() => state.Execute());
        Assert.That(unsetEx!.Message, Does.Contain("Unknown HeaderWithoutDerived type ID"));

        state.TypeID = (HeaderWithoutDerived.TypeIDs)200;
        Assert.That(state.TypeName, Is.EqualTo("Unknown (TypeID=200)"));
        Assert.That(state.SizeInBytes, Is.EqualTo(-1));

        var unknownEx = Assert.Throws<InvalidOperationException>(() => state.Execute());
        Assert.That(unknownEx!.Message, Does.Contain("Unknown HeaderWithoutDerived type ID"));
    }

    [Test]
    public void HeaderFieldProperties_ForwardToHeaderStorage()
    {
        var triangle = new Triangle { Header = { TypeID = Shape.TypeIDs.Triangle } };

        triangle.Generation = 5;
        Assert.That(triangle.Header.Generation, Is.EqualTo(5));

        triangle.Header.Generation = 8;
        Assert.That(triangle.Generation, Is.EqualTo(8));
    }

    [Test]
    public void HeaderPropertyForwarding_HandlesAccessorVariants()
    {
        var triangle = new Triangle { Header = { TypeID = Shape.TypeIDs.Triangle } };

        Assert.That(triangle.GetOnly, Is.EqualTo(101));

        triangle.SetOnly = 21;
        Assert.That(triangle.Header.ReadSetOnly(), Is.EqualTo(21));

        triangle.PrivateGetPublicSet = 31;
        Assert.That(triangle.Header.ReadPrivateGetPublicSet(), Is.EqualTo(31));

        triangle.Header.SetPublicGetPrivateSet(41);
        Assert.That(triangle.PublicGetPrivateSet, Is.EqualTo(41));
    }

    [Test]
    public void Wrapper_IsGenerated_AndForwardsCalls()
    {
        var wrapperType = typeof(Shape).GetNestedType("Wrapper");
        Assert.That(wrapperType, Is.Not.Null);

        var structLayout = wrapperType!.StructLayoutAttribute;
        Assert.That(structLayout, Is.Not.Null);
        Assert.That(structLayout!.Value, Is.EqualTo(LayoutKind.Explicit));

        var expectedSize = RoundUpToUlongSize(Math.Max(UnsafeUtility.SizeOf<Triangle>(), UnsafeUtility.SizeOf<Square>()));
        Assert.That(structLayout.Size, Is.EqualTo(expectedSize));

        var wrapper = new Shape.Wrapper
        {
            Header = new()
            {
                TypeID = Shape.TypeIDs.Triangle,
            },
            Generation = 5,
        };

        Assert.That(wrapper.Header.Generation, Is.EqualTo(5));

        wrapper.Header.Generation = 8;
        Assert.That(wrapper.Generation, Is.EqualTo(8));

        Assert.That(wrapper.GetOnly, Is.EqualTo(101));
        wrapper.SetOnly = 21;
        Assert.That(wrapper.Header.ReadSetOnly(), Is.EqualTo(21));

        wrapper.PrivateGetPublicSet = 31;
        Assert.That(wrapper.Header.ReadPrivateGetPublicSet(), Is.EqualTo(31));

        wrapper.Header.SetPublicGetPrivateSet(41);
        Assert.That(wrapper.PublicGetPrivateSet, Is.EqualTo(41));

        ref var asTriangle = ref wrapper.AsTriangle();
        Assert.That(asTriangle.Sides, Is.EqualTo(3));

        var triangle = new Triangle { Header = { TypeID = Shape.TypeIDs.Triangle } };
        ref var wrappedTriangle = ref triangle.Wrap();
        wrappedTriangle.Generation = 13;
        Assert.That(triangle.Header.Generation, Is.EqualTo(13));

        ref var wrappedHeader = ref triangle.Header.Wrap();
        wrappedHeader.Generation = 17;
        Assert.That(triangle.Header.Generation, Is.EqualTo(17));

        Shape.Interface polymorphic = wrapper;
        Assert.That(polymorphic.Sides, Is.EqualTo(3));
        Assert.That(polymorphic.Perimeter(2), Is.EqualTo(6));
        Assert.That(polymorphic.TryGetScaledPerimeter(3, out var perimeter), Is.True);
        Assert.That(perimeter, Is.EqualTo(9));
        Assert.That(polymorphic.GetResult(10).Value, Is.EqualTo(13));
    }

    [Test]
    public void Wrapper_Size_RoundsUp_ToUlongBoundary()
    {
        var wrapperType = typeof(CompactShape).GetNestedType("Wrapper");
        Assert.That(wrapperType, Is.Not.Null);

        var structLayout = wrapperType!.StructLayoutAttribute;
        Assert.That(structLayout, Is.Not.Null);
        Assert.That(structLayout!.Value, Is.EqualTo(LayoutKind.Explicit));

        var rawSize = Math.Max(UnsafeUtility.SizeOf<CompactShape>(), UnsafeUtility.SizeOf<CompactShapeA>());
        Assert.That(rawSize, Is.LessThan(sizeof(ulong)));
        Assert.That(structLayout.Size, Is.EqualTo(sizeof(ulong)));
    }

    static int RoundUpToUlongSize(int sizeInBytes)
        => sizeInBytes % sizeof(ulong) is 0
            ? sizeInBytes
            : sizeInBytes + sizeof(ulong) - sizeInBytes % sizeof(ulong);
}
