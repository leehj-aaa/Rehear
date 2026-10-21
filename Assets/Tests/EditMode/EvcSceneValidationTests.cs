using NUnit.Framework;
using Rehear.Evc.Editor;

namespace Rehear.Evc.Tests
{
    public sealed class EvcSceneValidationTests
    {
        [Test]
        public void PresentationScene_HasTenOrderedSeatsAndNoMissingScripts()
        {
            Assert.That(EvcProjectValidator.ValidatePresentationScene(), Is.Empty);
        }
    }
}
