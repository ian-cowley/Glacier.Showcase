window.glacierShowcase = {
    resetChatLayout: function () {
        const textarea = document.getElementById("chatTextarea");
        if (textarea) {
            textarea.style.height = "auto";
        }
        const history = document.getElementById("chatHistory");
        if (history) {
            history.scrollTop = history.scrollHeight;
        }
    }
};
