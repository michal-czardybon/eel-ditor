using System.Diagnostics;
using EelDitor.Core.Outline;

namespace EelDitor.Core.Tests;

/// <summary>The contents (Contents tab) of source files, HTML and XML.</summary>
public class OutlineTests
{
    /// <summary>"line|  text", indented by level.</summary>
    private static string[] Show(IEnumerable<OutlineItem> items) => [.. items.Select(i => $"{i.Line}|{new string(' ', 2 * (i.Level - 1))}{i.Text}")];

    private static string[] Names(string cpp) => [.. CppOutline.Of(cpp).Select(i => new string(' ', 2 * (i.Level - 1)) + i.Text)];

    [Fact]
    public void Cpp_NamespacesTypesAndFunctions_Nested()
    {
        const string text = """
            #include <vector>
            // class NotThis {
            namespace app::ui {
            class Widget final : public Base<int>, private Other {
                Q_OBJECT
            public:
                Widget();
                explicit Widget(int x = f({1, 2})) : Base{x}, _a{1}, _b(2) { if (x) { g(); } }
                virtual ~Widget() = default;
                bool operator==(const Widget& o) const { return true; }
                operator bool() const;
                void operator()(int) noexcept;
                std::vector<std::function<void(int)>> callbacks;
                void (*pointer)(int);
                int a{0}, b = f(3);
                enum class Kind : unsigned { One, Two };
                struct Inner { int x; void run(); };
                using Ptr = std::shared_ptr<Widget>;
            private slots:
                void onClick();
                friend class Friend;
            };
            }

            template <typename T, typename = std::enable_if_t<(sizeof(T) > 2)>>
            auto app::ui::Widget::make(T t) -> std::vector<T>
            {
                struct Local {};
                return {};
            }
            """;
        Assert.Equal(
        [
            "2|namespace app::ui",
            "3|  class Widget",
            "6|    Widget()",
            "7|    Widget()",
            "8|    ~Widget()",
            "9|    operator==()",
            "10|    operator bool()",
            "11|    operator()()",
            "15|    enum class Kind",
            "16|    struct Inner",
            "16|      run()",
            "17|    using Ptr",
            "19|    onClick()",
            "25|app::ui::Widget::make()",
        ], Show(CppOutline.Of(text)));
    }

    [Theory]
    [InlineData("typedef struct _P { int x; } P, *PP;", "struct P")]
    [InlineData("typedef struct { int x; } P;", "struct P")]
    [InlineData("typedef enum { A, B } E;\nint f(void) { return 0; }", "enum E", "f()")]
    [InlineData("typedef int (*Callback)(int, void*);", "typedef Callback")]
    [InlineData("typedef unsigned char Buffer[16];", "typedef Buffer")]
    [InlineData("static struct point make(int x) { return p; }", "make()")]
    [InlineData("static const struct point origin = { 0, 0 };\nint table[] = { 1, 2 };")]
    [InlineData("extern \"C\" {\nint f(int);\n}\nextern \"C\" void g() {}", "f()", "g()")]
    [InlineData("struct A; class B; enum class C : int;")]
    [InlineData("namespace { int f() {} }\ninline namespace v1 { }\nnamespace a = b;\nusing namespace std;\nusing std::swap;", "namespace", "  f()", "namespace v1")]
    [InlineData("class __declspec(dllexport) A {}; class API_EXPORT B : C {}; struct alignas(16) [[nodiscard]] D {};", "class A", "class B", "struct D")]
    [InlineData("template<> struct hash<Foo<int>> { size_t operator()(int) const; };", "struct hash<Foo<int>>", "  operator()()")]
    [InlineData("template<class T> requires (A<T>) && B<T> void f(T);\ntemplate<class T> concept Small = requires(T t) { t.x; };", "f()", "concept Small")]
    [InlineData("TEST(Suite, Name) { }\nTEST_F(A,\n  B) { }\nint main() { }", "TEST(Suite, Name)", "TEST_F(A, B)", "main()")]
    [InlineData("DECLARE_THINGS(x);\nDECLARE_OTHER(x)\nvoid f() {}\nFoo x(1); std::string s(\"a\"); static_assert(sizeof(int) == 4);", "f()")]
    [InlineData("BOOL WINAPI DllMain(HINSTANCE h) { }\nstd::ostream& operator<<(std::ostream& o, A a);\nvoid* A::operator new(size_t);", "DllMain()", "operator<<()", "A::operator new()")]
    [InlineData("A::A() : x{1}, y{} {}\nA::~A() {}\ntemplate<class T> A<T>::A(int) try : B<T>{1} {} catch (...) {}\nvoid g();", "A::A()", "A::~A()", "A<T>::A()", "g()")]
    [InlineData("auto f = [](int x) { return x; };\nauto s = R\"x(class No { \" )x\"; char c = '{'; int n = 1'000;\nvoid g() {}", "g()")]
    [InlineData("union U { struct { int a; }; struct { int b; } named; };", "union U", "  struct", "  struct named")]
    [InlineData("#define M(x) class x { \\\n  void no();\nclass A { };", "class A")]
    [InlineData("}\n}\nvoid f() {}", "f()")]
    [InlineData("class A {\n  void f(", "class A")]
    [InlineData("int a{1}, b{2}; X x{1}, y(2); void f();", "f()")]
    [InlineData("")]
    public void Cpp_Declarations(string text, params string[] expected) => Assert.Equal(expected, Names(text));

    [Fact]
    public void Cpp_TheBranchesOfIf_AreEachReadAlone()
    {
        Assert.Equal(["f()", "f()", "g()"], Names("#if A\nvoid f(int) {\n#else\nvoid f() {\n#endif\n#ifdef B\n if (x) {\n#elif C\n if (y) {\n#endif\n }\n}\nvoid g() {}"));
        Assert.Equal(["class A", "  f()", "g()"], Names("#if 0\nclass No {\n#if X\n#else\n#endif\n#else\nclass A {\n#endif\nvoid f();\n};\n#if 0\n{{{\n#endif\nvoid g();"));
    }

    [Fact]
    public void Html_FourLevels_WithoutPartsOfSentences()
    {
        const string text = "<!DOCTYPE html>\n<html>\n<head><meta name=\"viewport\"><title>Moja &amp; strona</title>\n<script src=\"a.js\">if (a<b) '<div>'</script></head>\n"
            + "<body>\n<div id=\"main\" class=\"x\">\n<h1>Witaj <b>świecie</b></h1>\n<div><p>za głęboko</div></div>\n<ul class=\"menu big\">\n<li>Raz\n<li>Dwa</ul></body></html>";
        Assert.Equal(
        [
            "1|html", "2|  head", "2|    meta viewport", "2|    title: Moja & strona", "3|    script a.js", "4|  body",
            "5|    div #main", "6|      h1: Witaj świecie", "7|      div", "8|    ul .menu", "9|      li: Raz", "10|      li: Dwa",
        ], Show(MarkupOutline.Html(text)));
    }

    [Fact]
    public void Xml_FourLevels_NamesTheElementsByTheirAttributesOrText()
    {
        const string text = "<?xml version=\"1.0\"?>\r\n<!DOCTYPE a [ <!ENTITY b \"c>\"> ]>\r\n<Project Sdk=\"x\">\r\n  <!-- <No/> -->\r\n  <PropertyGroup>\r\n    <Version>1.2 &lt;3</Version>\r\n  </PropertyGroup>\r\n"
            + "  <Item Include='a > b' id=\"7\"/>\r\n  <a><b><c>\r\n<d/><![CDATA[<x>]]></c></b></a>\r\n  <żółw x:Name=\"Ala\"\r\n/></Project>";
        Assert.Equal(
        [
            "2|Project", "4|  PropertyGroup", "5|    Version: 1.2 <3", "7|  Item \"7\"", "8|  a", "8|    b", "8|      c", "10|  żółw \"Ala\"",
        ], Show(MarkupOutline.Xml(text)));
    }

    [Fact]
    public void Xml_WhileItIsTyped_TheRestStaysInPlace()
    {
        Assert.Equal(["0|a", "0|  b", "1|  c", "2|d"], Show(MarkupOutline.Xml("<a><b></b></x>\n<c><\n</a><d")));
        Assert.Equal(["0|a", "0|  b", "0|    c", "1|d"], Show(MarkupOutline.Xml("<a><b><c></a>\n<d/>")));
    }

    [Fact]
    public void CSharp_NamespacesTypesAndMethods()
    {
        const string text = """"
            using System;
            namespace App.Core;
            [Attr("class No {")]
            public abstract partial class A<T> : B<T>(1), IList<T> where T : class, new()
            {
                private int _x = F(1), _y; public int X { get; set; } = 5; public string Y => G("}") ;
                public A(int x) : this(x, $"{x switch { 1 => "}", _ => $"{x}" }}") { void Local() { } }
                ~A() { }
                public (int A, int B) Pair(string? s = null) => (1, 2);
                abstract Dictionary<int, List<string>> Map<K>(K k) where K : new();
                void IList<T>.Add(T item) { }
                public static bool operator ==(A<T> a, A<T> b) => a > b;
                public static explicit operator int(A<T> a) => 1;
                public int this[int i] { get { return i; } }
                public event Action E { add { } remove { } }
                string s = @"c:\", r = """class No { " """; char c = '{';
                delegate void D(int x);
                enum Kind { One = 1, Two }
            #if DEBUG
                void Debug() {
            #else
                void Debug(int x) {
            #endif
                }
            }
            public record struct P(int X, int Y);
            record Q(int X) { interface I { int M(); } }
            """";
        Assert.Equal(
        [
            "1|namespace App.Core", "3|  class A<T>", "6|    A()", "7|    ~A()", "8|    Pair()", "9|    Map()", "10|    IList<T>.Add()", "11|    operator ==()", "12|    operator int()",
            "16|    delegate D", "17|    enum Kind", "19|    Debug()", "25|  record struct P", "26|  record Q", "26|    interface I", "26|      M()",
        ], Show(CSharpJavaOutline.CSharp(text)));
        // Top-level statements: only the functions among them.
        Assert.Equal(["2|Run()", "3|class C"], Show(CSharpJavaOutline.CSharp("var app = Make(() => { });\napp.Map(\"/\", x => { F(); }); await Go(1); if (a(b)) { }\nstatic async Task Run(int x) { }\nclass C;")));
    }

    [Fact]
    public void Java_TypesAndMethods()
    {
        const string text = """"
            package a.b;
            import static x.Y.*;
            @Entity(name = "class No {")
            public final class A<T extends Comparable<T>> extends B<T> implements C, D {
                private final Map<String, List<T>> map = new HashMap<>() {{ put("a", f(1)); }};
                static { init(); }
                public A(int x) throws E { this(x, 'c'); }
                @Override public @Nullable String get(int i) { return """
                    class No { \""" } """; }
                public static <K, V> Map<K, V> of(K k) { Runnable r = () -> { }; return null; }
                protected abstract int[] sizes();
                enum Color { RED(1) { int f() { return 1; } }, GREEN(2); Color(int x) { } int f() { return 0; } }
                public sealed interface Shape permits X { double area(); default int n() { return 1; } }
                record Point(int x, int y) { Point { check(x); } }
                @interface Mark { int value() default 3; }
            }
            """";
        Assert.Equal(
        [
            "3|class A<T extends Comparable<T>>", "6|  A()", "7|  get()", "9|  of()", "10|  sizes()", "11|  enum Color", "11|    Color()", "11|    f()",
            "12|  interface Shape", "12|    area()", "12|    n()", "13|  record Point", "14|  @interface Mark", "14|    value()",
        ], Show(CSharpJavaOutline.Java(text)));
    }

    [Fact]
    public void Script_ClassesFunctionsAndTypes()
    {
        const string text = """
            'use strict'
            import { a } from 'b'
            export default class A extends mix({ x: 1 }) {
              #tree
              static list = [1, 2]
              size: number
              handler = async (e) => { class No {} }
              constructor(x) { super(`class ${x ? `{${"}"}` : '{'}`) }
              get value() { return /[/}]class {/.test(x) }
              async *items() { }
              #hidden(x: { a: number }): { b: number } { return x / 2 / 3 }
              [Symbol.iterator]() { }
              @Input({ a: 1 }) name?: string = f(1)
              static run<T extends B>(x: T): void { function no() { } }
            }
            export async function load(x) { const no = () => 1 }
            function* gen() { }
            const add = (a, b) => a + b, other = 1
            export const View: React.FC<{ a: string }> = ({ a }) => {
              return <div className="x">Don't {a.map(x => { return <b>{x}</b> })}</div>
            }
            let plain = 5, text = f(x => x)
            let typed: Options
            interface Shape<T> extends B { area(x: number): number; name: string, run?(): void; f: (x: number) => void }
            export type Id = { a: number } | string
            declare function over(x: string): void
            const enum Kind { A, B }
            namespace N.M { export function inner() { } }
            exports.twice = function (x) { return x * 2 }
            const type = 1; type.x = 2; obj.class = { a() { } }
            """;
        Assert.Equal(
        [
            "2|class A", "6|  handler()", "7|  constructor()", "8|  get value", "9|  items()", "10|  #hidden()", "11|  [Symbol.iterator]()", "13|  run()",
            "15|load()", "16|gen()", "17|add()", "18|View()", "23|interface Shape", "23|  area()", "23|  run()", "24|type Id", "25|over()", "26|enum Kind", "27|namespace N.M", "27|  inner()", "28|exports.twice()",
        ], Show(ScriptOutline.Of(text)));
        Assert.Equal(["1|f()", "2|g()"], Show(ScriptOutline.Of("(function ($) {\n  function f() { }\n  var g = function () { }\n})(jQuery);\nfoo(function () { function no() { } })")));
        Assert.Equal(["0|default()", "1|class default"], Show(ScriptOutline.Of("export default function () { }\nexport default class { }")));
    }

    [Fact]
    public void Rust_ModulesTypesAndFunctions()
    {
        const string text = """
            //! struct No;
            use std::fmt::{self, Display};
            mod other;
            #[derive(Debug)]
            pub(crate) struct A<'a, T: Fn(i32) -> i32> { x: &'a T }
            struct Unit; struct Pair(i32, char);
            pub enum E { One { x: i32 }, Two }
            impl<'a, T> Display for A<'a, T> where T: Fn(i32) -> i32 {
                type Out = i32;
                const N: usize = { fn no() {} 3 };
                fn fmt(&self, f: &mut fmt::Formatter<'_>) -> impl Iterator<Item = u8> { let c = '{'; let s = r#"fn no() { " "#; fn no() {} }
                pub const unsafe extern "C" fn raw() {}
            }
            /* a /* nested */ fn no() {} */
            trait T: Send { fn must(&self) -> [u8; 3]; fn has() { } }
            mod inner { pub async fn deep() { b'\''; b"\"{"; } }
            extern "C" { fn puts(s: *const u8); }
            macro_rules! my { ($x:expr) => { fn no() {} }; }
            type R<T> = Result<T, E>;
            static X: i32 = 1;
            fn main() { println!("{}", 1); }
            """;
        Assert.Equal(
        [
            "4|struct A", "5|struct Unit", "5|struct Pair", "6|enum E", "7|impl Display for A<'a, T>", "8|  type Out", "10|  fmt()", "11|  raw()", "14|trait T", "14|  must()", "14|  has()",
            "15|mod inner", "15|  deep()", "16|puts()", "17|macro my!", "18|type R", "20|main()",
        ], Show(RustOutline.Of(text)));
    }

    [Fact]
    public void Python_ClassesAndFunctions_ByIndentation()
    {
        const string text = "\uFEFFimport a\r\n@deco(\r\n  x)\r\nclass A(B, metaclass=M):\r\n    \"\"\"class No:\r\n    def no(): \"\"\"\r\n    x = [\r\n1]\r\n    def f(self,\r\n  y=1):\r\n        def no(): pass\r\n"
            + "# def no():\r\n    async def g(self): return '\\'def no():'\r\n    if x:\r\n        class In:\r\n\t    def deep(self): pass\r\n    def h(self): pass\r\nif True:\r\n    def top(): pass\r\ntype X = int\r\nz = 1 + \\\r\ndef_ = 2\r\ndefined = 3\r\n";
        Assert.Equal(
            ["3|class A", "8|  f()", "12|  g()", "14|  class In", "15|    deep()", "16|  h()", "18|top()", "19|type X"], Show(PythonOutline.Of(text)));
        Assert.Equal(["1|f()"], Show(PythonOutline.Of("x = [1, 2\ndef f():\n  pass"))); // a bracket being typed
    }

    [Fact]
    public void Sql_WhatIsCreated()
    {
        const string text = """
            -- create table no (x int);
            CREATE TABLE IF NOT EXISTS [dbo].[Users] (id int, note varchar(9) DEFAULT 'create view no');
            create or alter proc dbo.GetUser @id int as begin create table #tmp (x int); select 'it''s', "create" end
            GO
            CREATE UNIQUE NONCLUSTERED INDEX ix_a ON Users(id);
            CREATE INDEX CONCURRENTLY ON t(x);
            create or replace function "My Schema".f(x int) returns int as $body$ begin create table no(x int); end $body$ language plpgsql;
            CREATE DEFINER=`root`@`%` PROCEDURE p() BEGIN SELECT 'it\'s create table no'; END;
            CREATE MATERIALIZED VIEW IF NOT EXISTS v AS SELECT 1;
            GRANT CREATE TABLE TO me; select 'C:\'; CREATE ROLE r;
            CREATE OR REPLACE PACKAGE BODY pkg AS
              PROCEDURE one IS BEGIN NULL; END one;
              FUNCTION two(x INT) RETURN INT IS BEGIN RETURN 1; END;
            END pkg;
            CREATE TRIGGER trg AFTER INSERT ON a BEGIN SELECT 1; END;
            CREATE EVENT TRIGGER ev ON ddl_command_end EXECUTE FUNCTION f();
            """;
        Assert.Equal(
        [
            "1|table dbo.Users", "2|procedure dbo.GetUser", "4|index ix_a", "6|function My Schema.f", "7|procedure p", "8|view v", "10|package body pkg", "11|  procedure one", "12|  function two", "14|trigger trg", "15|event trigger ev",
        ], Show(SqlOutline.Of(text)));
    }

    private static readonly Func<string, List<OutlineItem>>[] Readers =
        [CppOutline.Of, MarkupOutline.Html, MarkupOutline.Xml, CSharpJavaOutline.CSharp, CSharpJavaOutline.Java, ScriptOutline.Of, RustOutline.Of, PythonOutline.Of, SqlOutline.Of];

    /// <summary>Every beginning of a file (as when it is typed), and shuffled pieces, give some contents and end.</summary>
    [Fact]
    public void AnyText_IsRead_WithEntriesInOrderAndInTheFile()
    {
        string[] pieces = ["class A", "{", "}", "(", ")", "<", ">", ";", ":", "::", "template", "operator", "requires", "typedef", "struct", "enum", "namespace", "x", "~", "=", "\"", "'", "#if 0\n", "#if A\n", "#else\n", "#endif\n",
            "\n", "\r\n", "R\"(", "/*", "*/", "//", "\\", "[", "]", ",", "*", "&&", "extern \"C\"", "<a ", "</a>", "<!--", "-->", "<![CDATA[", "<!", "/>", "<?", "id=\"", "<p>", "using", "concept", "$\"", "$@\"", "`", "${", "$$", "=>", "->", "'a", "/", "@", "function", "const", "get", "async", "fn", "impl", "mod", "def f():", "    ", "record", "operator ", "create ", "table ", ".", "#", "!", "decltype", "0", "public"];
        var random = new Random(7);
        for (int round = 0; round < 20000; round++)
        {
            string text = string.Join(random.Next(2) == 0 ? " " : "", Enumerable.Range(0, random.Next(1, 40)).Select(_ => pieces[random.Next(pieces.Length)]));
            int lines = text.Replace("\r\n", "\n").Split('\n', '\r').Length;
            foreach (var read in Readers)
            {
                List<OutlineItem> items;
                try { items = read(text); }
                catch (Exception e) { throw new Exception(text, e); }
                Assert.All(items, i => Assert.True(i.Line >= 0 && i.Line < lines && i.Level >= 1 && i.Text.Length > 0, text));
                Assert.True(items.Select(i => i.Line).SequenceEqual(items.Select(i => i.Line).Order()), text);
            }
        }
    }

    [Fact]
    public void HugeAndHostileFiles_AreReadInReasonableTime()
    {
        const int n = 200_000;
        string[] cpp = [string.Concat(Enumerable.Repeat("namespace a {", n)), new('{', n), string.Concat(Enumerable.Repeat("a{}", n)), string.Concat(Enumerable.Repeat("a<{}", n)), string.Concat(Enumerable.Repeat("f(int,{}", n)), new('(', n), string.Concat(Enumerable.Repeat("a<", n)),
            string.Concat(Enumerable.Repeat("#if A\nvoid f() {\n", n)), string.Concat(Enumerable.Repeat("void f(int a) { g(a); }\n", n)), string.Concat(Enumerable.Repeat("template<class T = X{", n))];
        string[] xml = [string.Concat(Enumerable.Repeat("<a>", n)), string.Concat(Enumerable.Repeat("<a>", n)) + string.Concat(Enumerable.Repeat("</b></a>", n)), string.Concat(Enumerable.Repeat("<a b='", n)), string.Concat(Enumerable.Repeat("<a id='x'>t</a>\n", n))];
        foreach (string text in cpp) InTime(() => CppOutline.Of(text), text);
        string[] others = [string.Concat(Enumerable.Repeat("class A {", n)), string.Concat(Enumerable.Repeat("a<", n)), new('(', n), string.Concat(Enumerable.Repeat("$\"{", n)), string.Concat(Enumerable.Repeat("`${", n)), string.Concat(Enumerable.Repeat("a: b ", n)),
            string.Concat(Enumerable.Repeat("impl<", n)), string.Concat(Enumerable.Repeat("const a: ", n)), string.Concat(Enumerable.Repeat("(async ", n)), string.Concat(Enumerable.Repeat("create ", n)), string.Concat(Enumerable.Repeat("a.", n)), string.Concat(Enumerable.Repeat("[\n", n)), string.Concat(Enumerable.Repeat("$a", n)), string.Concat(Enumerable.Repeat("mod ", n))];
        foreach (string text in others)
            foreach (var read in Readers) InTime(() => read(text), text);
        foreach (string text in xml) InTime(() => MarkupOutline.Xml(text), text);

        static void InTime(Action read, string text)
        {
            var clock = Stopwatch.StartNew();
            read();
            Assert.True(clock.Elapsed.TotalSeconds < 10, $"{clock.Elapsed.TotalSeconds:0.0} s: {text[..30]}");
        }
    }
}
