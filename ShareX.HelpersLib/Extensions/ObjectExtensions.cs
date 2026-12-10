#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

// Source: https://github.com/Burtsev-Alexey/net-object-deep-copy

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ShareX.HelpersLib
{
    public static class ObjectExtensions
    {
        private static readonly Func<object, object> MemberwiseCloneDelegate =
            (Func<object, object>)Delegate.CreateDelegate(
                typeof(Func<object, object>),
                typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance));

        private static readonly ConcurrentDictionary<Type, FieldInfo[]> NonPrimitiveFieldsCache = new();

        public static bool IsPrimitive(this Type type)
        {
            if (type == typeof(string)) return true;
            if (type.IsValueType)
            {
                return type.IsPrimitive || type.IsEnum ||
                    type == typeof(decimal) || type == typeof(DateTime) || type == typeof(DateTimeOffset) ||
                    type == typeof(TimeSpan) || type == typeof(Guid) ||
                    type == typeof(Point) || type == typeof(PointF) ||
                    type == typeof(Size) || type == typeof(SizeF) ||
                    type == typeof(Rectangle) || type == typeof(RectangleF) ||
                    type == typeof(Color);
            }
            return false;
        }

        private static FieldInfo[] GetFieldsToCopy(Type type)
        {
            return NonPrimitiveFieldsCache.GetOrAdd(type, static t =>
            {
                List<FieldInfo> fields = new();
                for (Type current = t; current != null && current != typeof(object); current = current.BaseType)
                {
                    foreach (FieldInfo field in current.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        if (!IsPrimitive(field.FieldType))
                        {
                            fields.Add(field);
                        }
                    }
                }
                return fields.ToArray();
            });
        }

        public static object Copy(this object originalObject)
        {
            if (originalObject == null) return null;
            if (IsPrimitive(originalObject.GetType())) return originalObject;
            return InternalCopy(originalObject, new Dictionary<object, object>(16, ReferenceEqualityComparer.Instance));
        }

        private static object InternalCopy(object originalObject, Dictionary<object, object> visited)
        {
            if (originalObject == null) return null;
            Type typeToReflect = originalObject.GetType();
            if (IsPrimitive(typeToReflect)) return originalObject;
            if (visited.TryGetValue(originalObject, out object existing)) return existing;
            if (typeof(Delegate).IsAssignableFrom(typeToReflect)) return null;
            object cloneObject = MemberwiseCloneDelegate(originalObject);
            // Register before copying array elements so arrays that reference themselves don't recurse forever.
            visited.Add(originalObject, cloneObject);
            if (typeToReflect.IsArray)
            {
                Type arrayType = typeToReflect.GetElementType();
                if (!IsPrimitive(arrayType))
                {
                    Array clonedArray = (Array)cloneObject;
                    if (clonedArray.Rank == 1 && clonedArray.GetLowerBound(0) == 0)
                    {
                        int len = clonedArray.Length;
                        for (int i = 0; i < len; i++)
                        {
                            object elem = clonedArray.GetValue(i);
                            if (elem != null)
                            {
                                clonedArray.SetValue(InternalCopy(elem, visited), i);
                            }
                        }
                    }
                    else
                    {
                        clonedArray.ForEach((array, indices) => array.SetValue(InternalCopy(clonedArray.GetValue(indices), visited), indices));
                    }
                }
            }
            FieldInfo[] fields = GetFieldsToCopy(typeToReflect);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo fieldInfo = fields[i];
                object originalFieldValue = fieldInfo.GetValue(originalObject);
                if (originalFieldValue == null) continue;
                object clonedFieldValue = InternalCopy(originalFieldValue, visited);
                fieldInfo.SetValue(cloneObject, clonedFieldValue);
            }
            return cloneObject;
        }

        public static T Copy<T>(this T original)
        {
            return (T)Copy((object)original);
        }
    }

    public class ReferenceEqualityComparer : EqualityComparer<object>
    {
        public static readonly ReferenceEqualityComparer Instance = new();

        public override bool Equals(object x, object y)
        {
            return ReferenceEquals(x, y);
        }

        public override int GetHashCode(object obj)
        {
            return RuntimeHelpers.GetHashCode(obj);
        }
    }

    public static class ArrayExtensions
    {
        public static void ForEach(this Array array, Action<Array, int[]> action)
        {
            if (array.LongLength == 0) return;
            ArrayTraverse walker = new ArrayTraverse(array);
            do action(array, walker.Position);
            while (walker.Step());
        }
    }

    internal class ArrayTraverse
    {
        public int[] Position;
        private int[] maxLengths;

        public ArrayTraverse(Array array)
        {
            maxLengths = new int[array.Rank];
            for (int i = 0; i < array.Rank; ++i)
            {
                maxLengths[i] = array.GetLength(i) - 1;
            }
            Position = new int[array.Rank];
        }

        public bool Step()
        {
            for (int i = 0; i < Position.Length; ++i)
            {
                if (Position[i] < maxLengths[i])
                {
                    Position[i]++;
                    for (int j = 0; j < i; j++)
                    {
                        Position[j] = 0;
                    }
                    return true;
                }
            }
            return false;
        }
    }
}