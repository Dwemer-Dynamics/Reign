using System.Reflection;
using Reign.Client.UI.EventArt;
using TaleWorlds.GauntletUI;
using TaleWorlds.GauntletUI.BaseTypes;
using TaleWorlds.TwoDimension;

namespace Reign.Client.UI.Widgets
{
    public sealed class ReignEventArtWidget : TextureWidget
    {
        private static readonly PropertyInfo TextureProviderProperty =
            typeof(TextureWidget).GetProperty("TextureProvider", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private string _eventImageId;

        public ReignEventArtWidget(UIContext context) : base(context)
        {
            // Gauntlet's stock resource provider expects a name; event art has its own provider.
            TextureProviderName = string.Empty;
        }

        public string EventImageId
        {
            get { return _eventImageId; }
            set
            {
                if (value != _eventImageId)
                {
                    _eventImageId = value;
                    RefreshTexture();
                }
            }
        }

        protected override void OnRender(TwoDimensionContext twoDimensionContext, TwoDimensionDrawContext drawContext)
        {
            if (TextureProvider == null && !string.IsNullOrWhiteSpace(_eventImageId))
            {
                RefreshTexture();
            }

            base.OnRender(twoDimensionContext, drawContext);
        }

        private void RefreshTexture()
        {
            if (string.IsNullOrWhiteSpace(_eventImageId))
            {
                TextureProviderProperty?.SetValue(this, null, null);
                Texture = null;
                return;
            }

            TextureProviderProperty?.SetValue(this, new ReignEventArtTextureProvider(_eventImageId), null);
        }
    }
}
