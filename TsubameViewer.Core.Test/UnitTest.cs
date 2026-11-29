
using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TsubameViewer.Core.Models.EBook;

namespace TsubameViewer.Core.Test
{
    [TestClass]
    public class UnitTest1
    {
        [TestMethod]
        public void TestMethod1()
        {
        }

        [TestMethod]
        public void EBookPreviewExtractsTextWithoutWhitespace()
        {
            var html = "<html xmlns='http://www.w3.org/1999/xhtml'><head><title>Title</title></head><body><p> First <b>line</b> &amp; text<br/>Second</p><p>Third</p></body></html>";
            Assert.AreEqual("Firstline&textSecondThird", EBookTextPreview.GetText(html, 100));
            Assert.AreEqual("Firstline&", EBookTextPreview.GetText(html, 10));
        }

        [TestMethod]
        public void EBookPreviewSkipsImagesAndNonBodyText()
        {
            var html = "<html><head><title>Title</title></head><body><style>body { color: red; }</style><svg><title>Image</title></svg><img alt='Cover' src='cover.jpg'/></body></html>";
            Assert.AreEqual(string.Empty, EBookTextPreview.GetText(html, 30));
        }

        [TestMethod]
        public void EBookPreviewSkipsEmptyBlocksAndRubyAnnotations()
        {
            var html = "<html><body><p><img src='cover.jpg'/></p><p><ruby>漢字<rp>(</rp><rt>かんじ</rt><rp>)</rp></ruby>です</p><p>Next</p></body></html>";
            Assert.AreEqual("漢字ですNext", EBookTextPreview.GetText(html, 30));
        }
    }
}
