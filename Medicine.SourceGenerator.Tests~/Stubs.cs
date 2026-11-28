static class Stubs
{
    public const string Core
        = """
          using System;

          namespace UnityEngine
          {
              public readonly struct EntityId : IEquatable<EntityId>
              {
                  public bool Equals(EntityId other)
                      => true;
              }

              public class Object
              {
                  public EntityId GetEntityId()
                      => default;

                  public static T[] FindObjectsOfType<T>() where T : Object
                      => Array.Empty<T>();

                  public static T? FindObjectOfType<T>() where T : Object
                      => default;

                  public static T? FindFirstObjectByType<T>() where T : Object
                      => default;

                  public static T? FindAnyObjectByType<T>() where T : Object
                      => default;

                  public static void Destroy(Object @object) { }
                  public static void DestroyImmediate(Object @object) { }
              }

              public class Component : Object
              {
                  public GameObject gameObject { get; } = new();

                  public T? GetComponent<T>() where T : Component
                      => default;

                  public T[] GetComponents<T>() where T : Component
                      => Array.Empty<T>();

                  public T? GetComponentInChildren<T>() where T : Component
                      => default;

                  public T[] GetComponentsInChildren<T>() where T : Component
                      => Array.Empty<T>();

                  public T? GetComponentInParent<T>() where T : Component
                      => default;

                  public T[] GetComponentsInParent<T>() where T : Component
                      => Array.Empty<T>();

                  public bool CompareTag(TagHandle tag)
                      => false;
              }

              public class Transform : Component { }
              public class Rigidbody : Component { }
              public readonly struct TagHandle { }

              public class GameObject : Object
              {
                  public void SetActive(bool value) { }

                  public bool CompareTag(TagHandle tag)
                      => false;
              }

              public class Behaviour : Component
              {
                  public bool enabled { get; set; }
              }

              public class MonoBehaviour : Behaviour { }

              [AttributeUsage(AttributeTargets.Class, Inherited = true)]
              public sealed class ExecuteAlways : Attribute { }

              [AttributeUsage(AttributeTargets.Field)]
              public sealed class SerializeField : Attribute { }

              [AttributeUsage(AttributeTargets.Field)]
              public sealed class HideInInspector : Attribute { }

              public class ScriptableObject : Object
              {
                  public static T CreateInstance<T>() where T : ScriptableObject, new()
                      => new T();
              }
          }

          namespace Medicine
          {
              [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
              public sealed class InjectAttribute : Attribute { }

              [AttributeUsage(AttributeTargets.Struct)]
              public sealed class UnionHeaderAttribute : Attribute { }

              [AttributeUsage(AttributeTargets.Struct)]
              public sealed class UnionAttribute : Attribute
              {
                  public UnionAttribute(byte id = 0) { }
              }

              [AttributeUsage(AttributeTargets.Struct)]
              public sealed class DisallowReadonlyAttribute : Attribute { }

              public sealed class SingletonAttribute : Attribute
              {
                  [Flags]
                  public enum Strategy : uint
                  {
                      Replace = 0,
                      KeepExisting = 1 << 0,
                      ThrowException = 1 << 1,
                      LogWarning = 1 << 2,
                      LogError = 1 << 3,
                      Destroy = 1 << 4,
                      AutoInstantiate = 1 << 5,
                  }

                  public SingletonAttribute(Strategy strategy = Strategy.Replace) { }
              }

              public sealed class TrackAttribute : Attribute
              {
                  public TrackAttribute(
                      SingletonAttribute.Strategy strategy = SingletonAttribute.Strategy.Replace,
                      bool transformAccessArray = false,
                      int initialCapacity = 64,
                      int transformDesiredJobCount = -1,
                      bool cacheEnabledState = false,
                      bool manual = false
                  ) { }
              }

              [AttributeUsage(AttributeTargets.Class)]
              public sealed class UnmanagedAccessAttribute : Attribute
              {
                  public UnmanagedAccessAttribute(params string[] memberNames) { }

                  public UnmanagedAccessAttribute(
                      bool safetyChecks,
                      bool includePublic = true,
                      bool includePrivate = true,
                      params string[] memberNames
                  ) { }
              }

              [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Enum | AttributeTargets.Delegate)]
              public sealed class UnmanagedAliasAttribute : Attribute
              {
                  public UnmanagedAliasAttribute(Type type) { }
              }

              [AttributeUsage(AttributeTargets.Method)]
              public sealed class UnmanagedInvokeAttribute : Attribute { }

              public readonly struct UnmanagedRef<T> where T : class
              {
                  public readonly nint Ptr;
                  public UnmanagedRef(nint ptr) => Ptr = ptr;
                  public UnmanagedRef(T value) => Ptr = default;
                  public T Resolve() => default!;
                  public bool Equals(UnmanagedRef<T> other) => Ptr == other.Ptr;
                  public override bool Equals(object? obj) => obj is UnmanagedRef<T> other && Equals(other);
                  public override int GetHashCode() => Ptr.GetHashCode();
                  public static bool operator ==(UnmanagedRef<T> left, UnmanagedRef<T> right) => left.Equals(right);
                  public static bool operator !=(UnmanagedRef<T> left, UnmanagedRef<T> right) => !left.Equals(right);
              }

              [AttributeUsage(AttributeTargets.Method | AttributeTargets.Property)]
              public sealed class WrapValueEnumerableAttribute : Attribute { }

              [AttributeUsage(AttributeTargets.Assembly)]
              public sealed class GenerateUnityConstantsAttribute : Attribute
              {
                  public GenerateUnityConstantsAttribute(string @namespace = "Medicine", string @class = "Constants") { }
              }

              public interface IInstanceIndex
              {
                  int InstanceIndex { get; set; }
              }

              public interface ICustomStorage<TStorage>
              {
                  void InitializeStorage(ref TStorage storage) { }
                  void DisposeStorage(ref TStorage storage) { }
                  void RegisterInstance(ref TStorage storage);
                  void UnregisterInstance(ref TStorage storage, int instanceIndex);
              }

              public interface ITrackInstanceIDs : ICustomStorage<ITrackInstanceIDs.Storage>
              {
                  void ICustomStorage<Storage>.InitializeStorage(ref Storage storage) { }
                  void ICustomStorage<Storage>.DisposeStorage(ref Storage storage) { }
                  void ICustomStorage<Storage>.RegisterInstance(ref Storage storage) { }
                  void ICustomStorage<Storage>.UnregisterInstance(ref Storage storage, int instanceIndex) { }

                  public sealed class Storage { }
              }

              public interface ITrackEntityIDs : ICustomStorage<ITrackEntityIDs.Storage>
              {
                  void ICustomStorage<Storage>.InitializeStorage(ref Storage storage) { }
                  void ICustomStorage<Storage>.DisposeStorage(ref Storage storage) { }
                  void ICustomStorage<Storage>.RegisterInstance(ref Storage storage) { }
                  void ICustomStorage<Storage>.UnregisterInstance(ref Storage storage, int instanceIndex) { }

                  public sealed class Storage { }
              }

              public interface IUnmanagedData<T> { }
              public interface IFindByID<T> { }
              public interface IFindByAssetID<T> { }

              public readonly struct TrackedInstances<T>
              {
                  public ImmediateEnumerable WithCopy
                      => default;

                  public StrideEnumerable WithStride(int stride)
                      => default;
              }

              public readonly struct ImmediateEnumerable { }
              public readonly struct StrideEnumerable { }
              public readonly struct LazyRef<T> where T : class { }
              public readonly struct LazyVal<T> where T : struct { }

              public static class Lazy
              {
                  public static LazyRef<T> From<T>(Func<T> init) where T : class
                      => default;

                  public static LazyVal<T> From<T>(in Func<T> init) where T : struct
                      => default;
              }

              public static class Find
              {
                  public static T? Singleton<T>()
                      => default;

                  public static TrackedInstances<T> Instances<T>()
                      => default;

                  public static T[] ObjectsByType<T>(bool includeInactive = false)
                      => Array.Empty<T>();
              }

              public static class MedicineExtensions
              {
                  public static T Optional<T>(this T value)
                      => value;

                  public static T Cleanup<T>(this T value, Action<T> action)
                      => value;
              }
          }

          namespace ZLinq
          {
              public interface IValueEnumerable<TEnumerator, TElement> { }
          }

          namespace Unity.Collections
          {
              public struct FixedString32Bytes
              {
                  string text;
                  public static implicit operator FixedString32Bytes(string value) => new() { text = value };
                  public void Append(int value) => text += value;
                  public override string ToString() => text;
              }

              public struct FixedString64Bytes
              {
                  string text;
                  public static implicit operator FixedString64Bytes(string value) => new() { text = value };
                  public void Append(int value) => text += value;
                  public override string ToString() => text;
              }
          }

          namespace Unity.Collections.LowLevel.Unsafe
          {
              public static class UnsafeUtility
              {
                  public static ref TTo As<TFrom, TTo>(ref TFrom value)
                      => ref System.Runtime.CompilerServices.Unsafe.As<TFrom, TTo>(ref value);

                  public static int SizeOf<T>()
                      => System.Runtime.CompilerServices.Unsafe.SizeOf<T>();

                  public static unsafe ref T AsRef<T>(void* ptr)
                      => throw new NotSupportedException();

                  public static unsafe void* AddressOf<T>(ref T value)
                      => default;
              }
          }

          namespace UnityEngine
          {
              public enum RuntimeInitializeLoadType
              {
                  AfterAssembliesLoaded,
                  SubsystemRegistration
              }

              [AttributeUsage(AttributeTargets.Method)]
              public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
              {
                  public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
              }
          }

          namespace UnityEditor
          {
              [AttributeUsage(AttributeTargets.Method)]
              public sealed class InitializeOnLoadMethodAttribute : Attribute { }
          }

          namespace Unity.Burst
          {
              [AttributeUsage(AttributeTargets.Method)]
              public sealed class BurstDiscardAttribute : Attribute { }

              public readonly struct FunctionPointer<T> where T : Delegate
              {
                  public FunctionPointer(IntPtr ptr) { }
                  public T Invoke => default!;
              }

              public struct SharedStatic<T>
              {
                  static T data;
                  public ref T Data => ref data;
                  public unsafe void* UnsafeDataPointer => default;

                  public static SharedStatic<T> GetOrCreate<TContext>()
                      => default;
              }
          }

          namespace Unity.Burst.CompilerServices
          {
              [AttributeUsage(AttributeTargets.Method)]
              public sealed class IgnoreWarningAttribute : Attribute
              {
                  public IgnoreWarningAttribute(int warning) { }
              }
          }

          namespace AOT
          {
              [AttributeUsage(AttributeTargets.Method)]
              public sealed class MonoPInvokeCallbackAttribute : Attribute
              {
                  public MonoPInvokeCallbackAttribute(Type type) { }
              }
          }
          """;
}
