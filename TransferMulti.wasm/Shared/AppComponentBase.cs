namespace TransferMulti.wasm.Shared
{
    public abstract partial class AppComponentBase : ComponentBase, IDisposable
    {
        [Inject, NotNull] protected IJSRuntime? JSRuntime { get; set; }
        [Inject, NotNull] protected NavigationManager? NavigationManager { get; set; }
        protected bool IsBusy { get; set; }

        [Parameter]
        public EventCallback Changed { get; set; }

        /// <summary>
        /// Dispose 方法
        /// </summary>
        /// <param name="disposing"></param>
        protected virtual void Dispose(bool disposing)
        {

        }

        /// <summary>
        /// Dispose 方法
        /// </summary>
        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        protected override void OnInitialized()
        {
            base.OnInitialized();
        }

    }
}
