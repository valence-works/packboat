namespace System.Runtime.CompilerServices;

/// <summary>Says that all types that derive from this one are in this assembly, so C# 15 can check that a switch handles each of them.</summary>
// The C# 15 compiler puts this on a closed class. Doing it here gives a program on .NET 11 the same, without a second build of this library for .NET 11.
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
internal sealed class IsClosedTypeAttribute : Attribute;
