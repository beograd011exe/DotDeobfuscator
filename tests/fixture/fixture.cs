// Imitates what Dotfuscator emits, in a program whose output must not change.
using System;
using System.Collections.Generic;

interface ia { string a(int x); }
class b : ia {
    public int f = 3;
    public virtual string a(int x) => "b" + x;
    public string a(string x) => x + f;
}
class c : b { public override string a(int x) => "c" + base.a(x); }
class d<T> {
    public T a;
    public T b(T x) { a = x; return a; }
}
static class e {
    // Same algorithm as Dotfuscator's decrypter.
    public static string b(string A_0, int A_1) {
        char[] array = A_0.ToCharArray();
        int num = 1234567 + A_1 + 11 + 22;
        for (int i = 0; i < array.Length; i++) {
            char ch = array[i];
            byte lo = (byte)((ch & 0xFF) ^ num++);
            byte hi = (byte)((ch >> 8) ^ num++);
            array[i] = (char)((lo << 8) | hi);
        }
        return string.Intern(new string(array));
    }
    // State machine with a branch, a loop and a try/finally, as produced by control flow obfuscation.
    public static int c(int A_0) {
        int num = 1, sum = 0, i = 0;
        while (true) {
            switch (num) {
                default: if (A_0 > 2) { num = 0; continue; } goto case 2;
                case 0: sum += 100; num = 2; continue;
                case 2: i = 0; num = 3; continue;
                case 3: if (i < A_0) { num = 4; continue; } num = 5; continue;
                case 4:
                    try { sum += i; if (i == 3) { num = 6; continue; } }
                    finally { sum += 1000; }
                    i++; num = 3; continue;
                case 6: sum += 7; num = 5; continue;
                case 5: return sum;
            }
        }
    }
    // The finally block itself moves the state: must not be threaded across.
    public static int d(int A_0) {
        int num = 0;
        while (true) {
            switch (num) {
                case 0: try { num = 1; continue; } finally { if (A_0 > 0) num = 2; }
                case 1: return 10;
                case 2: return 20;
            }
            return -1;
        }
    }
}
// Dotfuscator 7: a third, unused key argument, and the names of the evaluation edition.
static class eval_a {
    public static string eval_b(string A_0, int A_1, string A_2) {
        char[] array = A_0.ToCharArray();
        int num = (int)(2086002867 + A_1 + (nint)6 + (nint)46);
        for (int i = 0; i < array.Length; i++) {
            char ch = array[i];
            byte lo = (byte)((ch & 0xFF) ^ num++);
            byte hi = (byte)((ch >> 8) ^ num++);
            array[i] = (char)((lo << 8) | hi);
        }
        return string.Intern(new string(array));
    }
    public static void eval_c() {
        int num = 14;
        string text = "1XR6YQKNJQF66L17";
        Console.WriteLine(eval_b("\u82f5\u90f7\u88f9\u99fb\u9bfd", num, text));
        Console.WriteLine(eval_b("\u97f5\u8af7\u9df9\u89fb\u93fd\u65ff\u6c01\u7003\u7505\u2807\u7408", num, text));
    }
}
class Button { public string Name { get; set; } public event EventHandler Click; public void Press() => Click?.Invoke(this, EventArgs.Empty); }
class f {
    Button a = new Button();
    int id = 9;
    int g;
    EventHandler h;
    public int b() => g;
    public void b(int x) { g = x; }
    public void i(EventHandler x) { h = (EventHandler)Delegate.Combine(h, x); }
    public void j(EventHandler x) { h = (EventHandler)Delegate.Remove(h, x); }
    public f() { a.Name = "btnOk"; a.Click += c; }
    void c(object A_0, EventArgs A_1) { Console.WriteLine("[LoadData] pressed " + id); h?.Invoke(this, A_1); }
    public void d() => a.Press();
}
static class Program {
    static void Main() {
        Console.WriteLine(e.b("\ucaad\ud5af\ud1b1\uc6b3\ucfb5\uc8b7\uceb9\ud9bb\udabd\ue0bf\uaac1\u2dc3\uaac5\ua4c7\ua5c9", 5));
        eval_a.eval_c();
        ia x = new c();
        Console.WriteLine(x.a(1) + new b().a(2) + new b().a("s"));
        Console.WriteLine(new d<string>().b("generic") + new d<int>().b(4));
        for (int i = 0; i < 6; i++) Console.WriteLine(e.c(i) + " " + e.d(i));
        var form = new f();
        EventHandler handler = (s, a) => Console.WriteLine("raised " + form.b());
        form.i(handler); form.b(7); form.d(); form.j(handler); form.d();
        var list = new List<int> { 1, 2, 3 };
        foreach (var n in list) Console.Write(n);
        Console.WriteLine();
    }
}
