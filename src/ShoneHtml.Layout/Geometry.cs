// Copyright (c) 2026 Shone
// SPDX-License-Identifier: MIT

namespace ShoneHtml.Layout;

/// <summary>A two-dimensional point in CSS pixel coordinates.</summary>
public readonly record struct Point(double X, double Y)
{
    public static Point Zero => default;

    public Point Offset(double x, double y) => new(X + x, Y + y);

    public static Point operator +(Point left, Point right) => new(left.X + right.X, left.Y + right.Y);
    public static Point operator -(Point left, Point right) => new(left.X - right.X, left.Y - right.Y);
}

/// <summary>A width and height in CSS pixel coordinates.</summary>
public readonly record struct Size(double Width, double Height)
{
    public static Size Empty => default;

    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>An axis-aligned rectangle in CSS pixel coordinates.</summary>
public readonly record struct Rect(double X, double Y, double Width, double Height)
{
    public static Rect Empty => default;

    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public Size Size => new(Width, Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(Point point) => point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;

    public Rect Offset(double x, double y) => new(X + x, Y + y, Width, Height);
    public Rect Offset(Point offset) => Offset(offset.X, offset.Y);
}
