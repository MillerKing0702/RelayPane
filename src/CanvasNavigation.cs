using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace CollaborationChatPreview
{
    internal sealed partial class ChatWindow
    {
        private Grid viewport;
        private Border panSurface;
        private DrawingBrush dots;
        private readonly MatrixTransform camera = new MatrixTransform();
        private bool autoFit = true, panning;
        private double zoom = 1;
        private Vector cameraCenter;
        private Point lastPan;
        private Cursor openHand, closedHand;

        private void InitializeCanvas()
        {
            viewport = Element<Grid>("StageViewport");
            panSurface = Element<Border>("PanSurface");
            dots = ((DrawingBrush)panSurface.Background).Clone();
            panSurface.Background = dots;
            openHand = LoadHand("HandOpen.cur"); closedHand = LoadHand("HandClosed.cur");
            panSurface.Cursor = openHand;
            stage.RenderTransform = camera;
            viewport.SizeChanged += (s,e) => UpdateCamera();
            viewport.PreviewMouseWheel += (s,e) => {
                if (panning || movingPane != null || Mouse.Captured is Thumb) { e.Handled = true; return; }
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
                ZoomAt(e.GetPosition(viewport), zoom * Math.Pow(1.17, e.Delta / 120.0)); e.Handled = true;
            };
            panSurface.MouseLeftButtonDown += (s,e) => {
                if (e.ClickCount == 2) { ShowAllPanes(); e.Handled = true; return; }
                lastPan = e.GetPosition(viewport);
                panning = true;
                panSurface.Cursor = closedHand;
                e.Handled = true;
            };
            viewport.PreviewMouseMove += (s,e) => {
                var pointer=e.GetPosition(viewport);
                if (!new Rect(viewport.RenderSize).Contains(pointer)) { EndCanvasGesture(); return; }
                if (movingPane != null) { MoveDrag(e); return; }
                if (!panning) return;
                if (e.LeftButton != MouseButtonState.Pressed) { EndPan(); return; }
                var point = e.GetPosition(viewport);
                PanBy(point - lastPan);
                lastPan = point;
                e.Handled = true;
            };
            viewport.PreviewMouseLeftButtonUp += (s,e) => { if (movingPane != null) { EndDrag(e); return; } if (panning) { EndPan(); e.Handled = true; } };
            viewport.MouseLeave += (s,e) => { EndPan(); if (movingPane != null || Mouse.Captured is Thumb) EndCanvasGesture(); };
            Deactivated += (s,e) => EndCanvasGesture();
            StateChanged += (s,e) => {
                EndCanvasGesture();
                if (connections != null) connections.SetSuspended(WindowState == WindowState.Minimized);
                if (WindowState != WindowState.Minimized) UpdateCamera();
            };
            Closed += (s,e) => { EndCanvasGesture(); if (openHand != Cursors.Hand) openHand.Dispose(); if (closedHand != Cursors.Hand) closedHand.Dispose(); };
            Element<Button>("ZoomIn").Click += (s,e) => ZoomAt(ViewCenter(), zoom * 1.2);
            Element<Button>("ZoomOut").Click += (s,e) => ZoomAt(ViewCenter(), zoom / 1.2);
            Element<Button>("ZoomLevel").Click += (s,e) => { cameraCenter = new Vector(); ZoomAt(ViewCenter(),1); };
            Element<Button>("FitCanvas").Click += (s,e) => ShowAllPanes();
        }

        private static Cursor LoadHand(string name)
        {
            using (Stream input = typeof(ChatWindow).Assembly.GetManifestResourceStream(name))
                return input != null ? new Cursor(input) : Cursors.Hand;
        }

        private void EndPan() { panning = false; if (panSurface != null) panSurface.Cursor = openHand; }
        private void EndCanvasGesture()
        {
            EndPan();
            if (movingPane != null) CancelDrag();
            var grip = Mouse.Captured as Thumb;
            if (grip != null && grip.Name == "PaneResize" && Window.GetWindow(grip) == this) {
                grip.CancelDrag();
                if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            }
        }

        private Point ViewCenter() { return new Point(viewport.ActualWidth/2, viewport.ActualHeight/2); }
        private static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        private void RestoreCamera()
        {
            autoFit = !Finite(workspace.CanvasZoom) || workspace.CanvasZoom <= 0;
            zoom = autoFit ? 1 : WorkspaceLayout.Clamp(workspace.CanvasZoom,.06,3);
            cameraCenter = new Vector(Finite(workspace.CanvasX)?workspace.CanvasX:0,Finite(workspace.CanvasY)?workspace.CanvasY:0);
        }
        private void RememberCamera()
        {
            if (workspace == null) return;
            workspace.CanvasZoom = autoFit ? 0 : zoom;
            workspace.CanvasX = cameraCenter.X; workspace.CanvasY = cameraCenter.Y;
        }
        private void RevealPane(ChatPane pane)
        {
            Rect rect;
            if (placement==null || autoFit || !placement.Bounds.TryGetValue(pane,out rect)) return;
            var visible=camera.TransformBounds(rect);
            if (visible.IntersectsWith(new Rect(viewport.RenderSize))) return;
            cameraCenter=new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2)-placement.Center;
            UpdateCamera(); RememberCamera();
        }
        private void ShowAllPanes() { autoFit=true; cameraCenter=new Vector(); UpdateCamera(); RememberCamera(); }
        private void ZoomAt(Point pointer, double value)
        {
            if (placement == null || !Finite(value) || value<=0) return;
            double next=WorkspaceLayout.Clamp(value,.06,3);
            Vector relative=pointer-ViewCenter();
            cameraCenter += relative * (1/zoom - 1/next);
            zoom=next; autoFit=false; UpdateCamera(); RememberCamera();
        }
        private void PanBy(Vector motion)
        {
            if (placement == null) return;
            autoFit=false; cameraCenter -= motion / zoom;
            UpdateCamera(); RememberCamera();
        }
        private void UpdateCamera()
        {
            if (viewport == null || placement == null || WindowState == WindowState.Minimized ||
                viewport.ActualWidth < 2 || viewport.ActualHeight < 2) return;
            if (autoFit) {
                var scene = SceneBounds();
                cameraCenter = new Point(scene.Left+scene.Width/2,scene.Top+scene.Height/2) - placement.Center;
                zoom = WorkspaceLayout.Clamp(Math.Min((viewport.ActualWidth-18)/scene.Width,
                    (viewport.ActualHeight-28)/scene.Height), .06, 1);
            }
            var target=placement.Center+cameraCenter;
            Point center=ViewCenter();
            var m=new Matrix(zoom,0,0,zoom,center.X-target.X*zoom,center.Y-target.Y*zoom);
            if (camera.Matrix != m) camera.Matrix=m;
            double step=24*zoom;
            while (step<16) step*=2;
            dots.Viewport=new Rect(m.OffsetX%step,m.OffsetY%step,step,step);
            string label=Math.Round(zoom*100) + "%";
            var button=Element<Button>("ZoomLevel");
            if (!Equals(button.Content,label)) button.Content=label;
        }
    }
}
