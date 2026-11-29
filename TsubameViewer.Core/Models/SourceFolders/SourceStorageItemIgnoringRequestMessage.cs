using CommunityToolkit.Mvvm.Messaging.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace TsubameViewer.Core.Models.SourceFolders;

public class SourceStorageItemIgnoringRequestMessage : AsyncRequestMessage<StorageItemDeletionResult>
{
    public SourceStorageItemIgnoringRequestMessage(string path, string token)
    {
        Path = path;
        Token = token;
    }

    public string Path { get; }
    public string Token { get; }
}

public class StorageItemDeletionResult
{
    
}
